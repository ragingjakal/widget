using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal static class Checks
{
    static int checks;
    public static void Assert(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
        checks++;
    }

    static Storage Fixture(string folder)
    {
        var old = Directory.CreateDirectory(Path.Combine(folder,"python")).FullName;
        var store = new Storage(Path.Combine(folder,"wpf"));
        void Put(string name, string json) => File.WriteAllText(Path.Combine(old,"widget_" + name + ".json"),json);
        Put("config","""{"modules":["timer","notes","tasks"],"x":120,"y":150,"width":200,"height":700,"minutes":11,"topmost":true,"metrics":["ram"],"lang":"en","theme":"light","currencies":["KZT","CNY"]}""");
        Put("notes","""{"text":"Привет\nTest!"}""");
        Put("tasks","""[{"text":"Проверка","done":true},{"text":"Test","done":false}]""");
        Put("cache","""{"currency":{"date":"2026-01-01","rows":[{"code":"USD","name":"Доллар США","en":"US dollar","id":"R01235","nominal":1,"value":80,"diff":-0.1}]},"crypto":{"rows":[["BTC",94000,1.1]]}}""");
        var before = Directory.GetFiles(old).ToDictionary(f => f,File.ReadAllText);
        var original = new Profile { Notes = "local" };
        store.Save(original);
        var (data,cache) = Legacy.Import(old,original,new Cache(),1.5);
        var p = data.Settings;
        Assert(original.Notes == "local" && original.Tasks.Count == 0,"original kept");
        Assert(p.X == 80 && p.Y == 100 && p.Width == 280 && p.Height == 700,"geometry");
        Assert(p.Modules.SequenceEqual(["timer","notes","tasks"]) && p.MetricsShown.SequenceEqual(["ram"]),"modules");
        Assert(p.Lang == "en" && p.Theme == "light" && p.Topmost && p.TimerSeconds == 660,"preferences");
        Assert(p.Currencies.SequenceEqual(["KZT","CNY"]),"currency order");
        Assert(data.Notes == "Привет\nTest!" && data.Tasks[0].Done && !data.Tasks[1].Done,"import");
        Assert(cache.Currency?.Data.Rows[0].Code == "USD" && cache.Crypto?.Data[0].Value == 94000,"legacy cache");
        Assert(before.All(pair => File.ReadAllText(pair.Key) == pair.Value),"read only");
        store.Backup();
        store.Save(data);
        Assert(store.Load().Notes == data.Notes && File.Exists(store.StatePath + ".bak"),"save and read");
        Assert(Directory.GetFiles(store.Folder,"profile-before*.json").Single() is string backup &&
              File.ReadAllText(backup).Contains("local"),"backup");
        Put("config","""{"timer_seconds":3661,"minutes":1,"city":"Москва","lat":55.75,"lon":37.62}""");
        (data,_) = Legacy.Import(old,original,cache,1);
        Assert(data.Settings.TimerSeconds == 3661,"precise duration");
        Put("tasks","{");
        try { Legacy.Import(old,data,cache,1); throw new Exception("malformed file accepted"); }
        catch (System.Text.Json.JsonException) { Assert(store.Load().Tasks.Count == 2,"no partial writes"); }
        Put("tasks","[]");
        Put("cache","""{"currency":{"rows":null}}""");
        Assert(Legacy.Import(old,data,new Cache(),1).Item2.Currency == null,"corrupt legacy cache");
        File.WriteAllText(Path.Combine(store.Folder,"cache.json"),"""{"currency":{"data":null},"charts":{"USD":{"data":[]}}}""");
        var bad = store.LoadCache();
        Assert(bad.Currency == null && !bad.Charts.Any(),"discard stale invalid data");
        var when = DateTimeOffset.UtcNow;
        cache.Currency = new(when,new("2026-01-01",[
            cache.Currency!.Data.Rows[0],new("EUR","EUR","Евро","Euro",1,95.3,1.2),
            new("CNY","CNY","Китайский юань","Yuan",1,11.23,-.27),new("GBP","GBP","Фунт стерлингов","Pound",1,111.01,.84),
            new("KZT","KZT","Тенге","Tenge",100,15.78,.11)]));
        cache.Charts["USD"] = new(when,Enumerable.Range(1,20).Select(i =>
            new Sample(new DateOnly(2026,1,i),80 + Math.Sin(i * .6))).ToArray());
        cache.Weather = new(when,new("Москва",2,-4,-7,4,70,754,Enumerable.Range(1,3)
            .Select(i => new Day(new DateOnly(2026,1,i),71,2,-7)).ToArray()));
        store.SaveCache(cache);
        store.Save(data);
        return store;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var folder = Directory.CreateTempSubdirectory("WidgetChecks-");
        try
        {
            if(args is ["--catalog"])
            {
                CatalogChecks.Run(folder.FullName);
                Console.WriteLine($"PASS {checks}");
                return 0;
            }
            if(args.Length==2 && args[0]=="--update")
            {
                UpdateChecks.CheckUpdate(folder.FullName,args[1]);
                Console.WriteLine($"PASS {checks}");
                return 0;
            }
            if(args.Contains("--migration")) { ProfileChecks.Run(folder.FullName); Console.WriteLine($"PASS {checks}"); return 0; }
            var store = Fixture(folder.FullName);
            var app = new Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DesktopWidget;component/Styles.xaml", UriKind.Relative) });
            var window = new MainWindow(store,offline:true) { ShowActivated = false };
            bool started = false;
            window.ContentRendered += async (_,_) =>
            {
                if (started) return;
                started = true;
                try
                {
                    if (args.Contains("--responsive")) await window.CheckResponsive();
                    else if (args.Contains("--lifecycle")) await window.CheckLifecycle();
                    else if (args.Contains("--game")) await window.CheckGame();
                    else if (args.Contains("--tasks")) window.CheckTasks();
                    else if (args.Contains("--split")) window.CheckSplit();
                    else if (args.Contains("--smoke")) await window.Smoke();
                    else await window.Verify(args.Contains("--screens"),args.Contains("--windows"));
                    if (args.Contains("--network")) await Live();
                    Console.WriteLine($"PASS {checks}");
                    app.Shutdown(0);
                }
                catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
            };
            return app.Run(window);
        }
        finally { folder.Delete(recursive:true); }
    }

    static async Task Live()
    {
        async Task Probe(string name, Func<Task<int>> request)
        {
            try { Console.WriteLine($"{name}: {await request()}"); }
            catch (Exception e) { Console.WriteLine($"{name}: FAILED {e.Message}"); }
        }
        var city = new Preferences { City = "Москва", Lat = 55.75, Lon = 37.62 };
        await Task.WhenAll(
            Probe("rates",async () => (await Feed.Currency(default)).Rows.Length),
            Probe("chart",async () => (await Feed.History("R01235",default)).Length),
            Probe("crypto",async () => (await Feed.Crypto(default)).Length),
            Probe("weather",async () => (await Feed.Forecast(city,default)).Days.Length),
            Probe("city",async () => await Feed.FindCity(city,default) ? 1 : 0));
    }
}

internal sealed partial class MainWindow
{
    static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) yield return item;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in All<T>(VisualTreeHelper.GetChild(root,i))) yield return child;
    }

    void Capture(string name)
    {
        var bitmap = new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(this);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("screens");
        using var file = File.Create(Path.Combine("screens",name + ".png"));
        png.Save(file);
    }

    internal async Task CheckGame()
    {
        Assert(!Pref.Modules.Contains("dota") && Pref.ViewShortcut=="","opt-in");
        CheckMidway();
        Assert(ParseShortcut("Ctrl+Alt+W",out var mods,out var key) && mods==3 && key==87,"shortcut");
        Assert(!ParseShortcut("W",out _,out _) && !ParseShortcut("Alt+F12",out _,out _),"reserved");
        Pref.Modules = [..Pref.Modules,"dota"];
        active="dota";
        RenderShell();
        ShowPage();
        UpdateLayout();
        var search = All<TextBox>(current!).Single();
        search.Text="sNaP";
        UpdateLayout();
        var card=All<Button>(current!).Single(b=>b.ToolTip as string=="Snapfire");
        void ClickUI(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Button FindUI(string label)=>All<Button>(current!).First(b=>b.Content as string==label);
        ClickUI(card);
        UpdateLayout();
        Assert(All<TextBlock>(current!).Any(t=>t.Text=="Spread Shooter"),"native guide");
        var savedGuide=midway!.Current.Heroes["Snapfire"];
        foreach(var width in new[]{280,354,640})
        foreach(var count in new[]{6,8,9})
        {
            Width=width;
            midway.Current.Heroes["Snapfire"]=savedGuide with {Items=savedGuide.Items.Append("Wind Waker").Take(count).ToArray()};
            ShowPage();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            UpdateLayout();
            var edit=FindUI("Моя сборка");
            var view=All<ScrollViewer>(current!).First();
            Assert(edit.TranslatePoint(new Point(0,edit.ActualHeight),current!).Y<=view.TranslatePoint(new Point(),current!).Y+1,
                "header outside scroll");
            Assert(All<System.Windows.Controls.Primitives.UniformGrid>(current!).Take(2).Sum(g=>g.Children.Count)==count,"grid count");
        }
        midway.Current.Heroes["Snapfire"]=savedGuide;
        Width=354;
        ShowPage();
        UpdateLayout();
        ClickUI(FindUI("Моя сборка"));
        UpdateLayout();
        var editor=All<TextBox>(current!).Single();
        editor.Text="октарин";
        UpdateLayout();
        var suggestion=All<Button>(current!).First(b=>b.ToolTip as string=="Octarine Core");
        Assert(!midway!.Mine.Heroes.ContainsKey("Snapfire"),"no automatic selection");
        ClickUI(suggestion);
        UpdateLayout();
        ClickUI(All<Button>(current!).First(b=>b.ToolTip as string=="Ниже"));
        ClickUI(FindUI("Сохранить"));
        UpdateLayout();
        Assert(midway.Mine.Heroes["Snapfire"].Last().Name=="Octarine Core","save chosen candidate");
        Assert(midway.Mine.Heroes["Snapfire"][0].Name=="Daedalus","reorder");
        ClickUI(FindUI("‹ Герои"));
        UpdateLayout();
        search=All<TextBox>(current!).Single();
        await Task.Delay(600); // Let pending WM_SIZE and WPF rendering settle before toggling styles.
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var initial = GetStyle(hwnd,ExStyle);
        source = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
        source!.AddHook(WindowMessage);
        var position = (Left,Top,Width,Height);
        tray = new System.Windows.Forms.NotifyIcon();
        TrayMenu();
        try
        {
            const string chord = "Ctrl+Alt+Shift+F9";
            bool bound=BindShortcut(chord,()=>true,Console.WriteLine);
            if (bound)
            {
                Assert(!RegisterHotKey(hwnd,400,7,0x78),"collision");
                Assert(!BindShortcut("Ctrl+Shift+F8",()=>false,Console.WriteLine) && registeredKey==chord,"rollback");
            }
            else
            {
                Console.WriteLine("SKIP native registration; simulate WM_HOTKEY");
                Assert(hotkeyId==0 && registeredKey=="","no phantom binding");
                hotkeyId=101;
            }
            bool handled=false;
            WindowMessage(hwnd,0x312,hotkeyId,0,ref handled);
            await Task.Delay(350);
            Assert(handled && viewOnly && !IsHitTestVisible && ((int)GetStyle(hwnd,ExStyle)&PassiveStyles)==PassiveStyles,"passive");
            WindowMessage(hwnd,0x312,hotkeyId,0,ref handled);
            Assert(!viewOnly && IsHitTestVisible && GetStyle(hwnd,ExStyle)==initial,"restore");
            SetViewOnly(true);
            viewItem!.PerformClick();
            Assert(!viewOnly && (Left,Top,Width,Height)==position && active=="dota" && search.Text=="sNaP","tray exit");
            if (bound) Assert(BindShortcut("",()=>true,Console.WriteLine) && hotkeyId==0,"unbind");
            else hotkeyId=0;
        }
        finally
        {
            if (hotkeyId!=0) UnregisterHotKey(hwnd,hotkeyId);
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            tray=null;
        }
    }

    internal void CheckTasks()
    {
        profile.Tasks = [new("same",true),new("same",false),new("next",false)];
        Pref.TaskTools = true;
        active = "tasks";
        RenderShell();
        ShowPage();
        UpdateLayout();
        var filter = All<CheckBox>(current!).First();
        filter.IsChecked = true;
        filter.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        UpdateLayout();
        Assert(All<CheckBox>(current!).Count() == 3,"filter completed");
        var delete = All<Button>(current!).First(b => b.ToolTip as string == "Удалить");
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        Assert(store.Load().Tasks[0].Done && profile.Tasks.Count == 2,"delete correct duplicate");
        var undo = All<Button>(current!).First(b => b.Content as string == "Вернуть");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(store.Load().Tasks[1] == new Todo("same",false),"undo at original index");
    }

    internal void CheckSplit()
    {
        Assert(Split(["120,00","10","3"],true) == (12m,108m,36m),"discount");
        Assert(Split(["120.00","10","3"],false) == (12m,132m,44m),"tip");
        Assert(Split(["1","101","2"],true) == null && Split(["100","10","0"],false) == null,"bounds");
        Pref.Modules = ["split"];
        active = "split";
        RenderShell();
        ShowPage();
        UpdateLayout();
        Assert(All<TextBox>(current!).Count() == 3,"fields");
    }

    internal async Task Smoke()
    {
        void Click(string caption) => All<Button>(current!).First(b => b.Content as string == caption ||
            b.ToolTip as string == caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(tabs.Count == 7 && !Pref.ProbeGateway,"optional by default");
        for (int i=0;i<105;i++) Remember(new ClipEntry($"sample {i}"));
        Assert(history.Count == 100 && history[0].Label == "sample 104","clip limit");
        Listen();
        Assert(history.Count == 0 && !listening,"inactive history");
        Assert(AlarmWave(55).Length == 57644 && AlarmWave(0).Skip(44).All(b => b == 0),"alarm");
        foreach (var key in Palettes.Keys) { Pref.Theme = key; Theme(); }
        Pref.Theme = "dark";
        Theme();
        Width = MinWidth;
        Height = MinHeight;
        Pref.Snow = true;
        Theme();
        SelectTab("timer");
        await Task.Delay(420);
        Assert(snow.ActualHeight == ActualHeight && !snow.IsHitTestVisible,"snow bounds");
        var fonts = Fonts.GetFontFamilies(new Uri("pack://application:,,,/"), "./Fonts/");
        Assert(fonts.Any(x => x.FamilyNames.Values.Contains("Inter")),"embedded Inter");
        Assert(Edge(new(3,3)) == (-1,-1) && Edge(new(ActualWidth-3,3)) == (1,-1),"upper corners");
        foreach (double x in new[] { 3, ActualWidth/2, ActualWidth-3 })
            foreach (double y in new[] { 3, ActualHeight/2, ActualHeight-3 })
                if (y != 3 || x == ActualWidth/2) Assert(Edge(new(x,y)) == default,"inactive edge");
        Capture("winter-compact");
        await Task.Delay(4800);
        for (int i=0;i<34;i++)
        {
            snow.Sweep(new Point(18+i*5,ActualHeight-1));
            await Task.Delay(22);
        }
        await Task.Delay(330);
        Capture("winter-bank");
        for (int i=0;i<14;i++)
        {
            snow.Sweep(new Point(264-i*4,ActualHeight-1));
            await Task.Delay(22);
        }
        snow.Release();
        await Task.Delay(260);
        Capture("winter-reverse");
        Pref.Snow = false;
        Theme();
        Width = 690;
        Height = 530;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(ActualWidth == 690 && ActualHeight == 530 && MinWidth == 280 && MinHeight == 260,"manual bounds");
        var rect = new WindowRect { Left = -1210, Top = -12, Right = -520, Bottom = 518 };
        Fit(ref rect,new System.Drawing.Rectangle(-1200,0,1200,900),8);
        Assert(rect.Left == -1200 && rect.Right == -510 && rect.Top == 0 && rect.Bottom == 530,"move without stretching");
        OpenSettings();
        await Task.Delay(320);
        foreach (var box in All<CheckBox>(current!).Where(b => b.Content as string is "Сеть" or "Напоминания"))
            box.IsChecked = true;
        Click("Сохранить");
        Assert(tabs.Count == 9 && store.Load().Settings.Modules.Length == 9,"enable optional modules");
        SelectTab("network");
        await Task.Delay(350);
        Click("Подробности");
        Assert(monitorCts != null,"monitor active");
        SelectTab("reminders");
        await Task.Delay(350);
        Click("+  Напоминание");
        UpdateLayout();
        All<TextBox>(current!).First().Text = "Проверка";
        Click("Добавить");
        Assert(store.Load().Reminders.Single().Text == "Проверка" && reminderTimer.IsEnabled,"save reminder");
        profile.Reminders[0] = profile.Reminders[0] with { Due = DateTimeOffset.Now.AddMinutes(-1) };
        CheckReminders();
        UpdateLayout();
        Assert(store.Load().Reminders[0].Notified && !reminderTimer.IsEnabled,"due once");
        Click("+10");
        UpdateLayout();
        Assert(!profile.Reminders[0].Notified && reminderTimer.IsEnabled,"snooze");
        Click("Выполнить и убрать");
        Assert(store.Load().Reminders.Count == 0 && !reminderTimer.IsEnabled,"dismiss");
    }

    internal async Task Verify(bool screens, bool windows)
    {
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Button Labeled(string s) => All<Button>(current!).First(b => b.Content as string == s || b.ToolTip as string == s);
        Assert(tabs.Count == 7 && active == "currency","seven tabs");
        var times = new List<double>();
        for (int i = 0; i < 21; i++)
        {
            var key = Preferences.StandardTabs[(i+1) % 7];
            var sw = Stopwatch.StartNew();
            Click(tabs[key]);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            times.Add(sw.Elapsed.TotalMilliseconds);
            Assert(active == key && current!.ActualHeight > 0,"tab " + key);
            await Task.Delay(300);
        }
        times.Sort();
        Console.WriteLine($"21 switches, dispatch to ContextIdle ms: median={times[10]:F1} p95={times[19]:F1} max={times[20]:F1}");
        Assert(stage.Children.Count == 1,"animations completed");
        foreach (var key in Preferences.StandardTabs) SelectTab(key);
        await Task.Delay(400);
        Assert(stage.Children.Count == 1 && current!.Opacity == 1,"rapid switching");
        foreach (bool dark in new[]{true,false})
        {
            Width = dark ? 354 : MinWidth;
            Height = dark ? 344 : MinHeight;
            Pref.Lang = dark ? "ru" : "en";
            Pref.Theme = dark ? "dark" : "light";
            Theme();
            RenderShell();
            foreach (string key in Preferences.StandardTabs)
            {
                SelectTab(key);
                await Task.Delay(340);
                Assert(current!.ActualWidth > 200 && current.ActualHeight > 130 && current.Opacity > .99, "visible " + key);
                if (screens) Capture(key + "-" + Pref.Theme);
                if (key == "currency")
                {
                    Click(All<Button>(current).First());
                    await Task.Delay(350);
                    Assert(chart == "USD" && All<System.Windows.Shapes.Polyline>(current!).Any(),"chart");
                    if (screens) Capture("chart-" + Pref.Theme);
                    Click(Labeled(T("Назад","Back")));
                }
            }
            OpenSettings();
            await Task.Delay(350);
            if (screens) Capture("settings-" + Pref.Theme);
            var search = All<TextBox>(current!).First();
            foreach (string query in new[] {"тенге","tenge","kzt"})
            {
                search.Text = query;
                UpdateLayout();
                Assert(All<CheckBox>(current!).Count(c => c.Content as string == "KZT") == 1 &&
                      All<CheckBox>(current!).All(c => c.Content as string != "USD"),"filter " + query);
            }
            var scroll = All<ScrollViewer>(current!).First();
            double width = ActualWidth, height = ActualHeight;
            scroll.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,-120)
                { RoutedEvent = System.Windows.Input.Mouse.MouseWheelEvent });
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert(scroll.VerticalOffset > 0 && ActualWidth == width && ActualHeight == height,"wheel scroll only");
            CloseSettings();
        }
        await Task.Delay(350);
        Assert(ValidPart("99",0) && !ValidPart("60",1) && !ValidPart("ab",2) && !ValidPart("100",0),"bounds");
        foreach (var t in timerInputs!) t.Text = "0";
        Assert(!CommitDuration(),"zero timer rejected");
        timerInputs[2].Text = "1";
        Click(clockAction!);
        Assert(countdown.IsRunning && timerInputs[0].IsReadOnly,"start");
        await Task.Delay(130);
        Click(clockAction!);
        Assert(!countdown.IsRunning && countdown.ElapsedMilliseconds > 0,"pause");
        Click(clockAction!);
        SelectTab("notes");
        await Task.Delay(1300);
        Assert(!countdown.IsRunning && countdown.ElapsedTicks == 0,"background alarm");
        ((TextBox)current!).Text = "Новая запись";
        await Task.Delay(500);
        Assert(store.Load().Notes == "Новая запись","autosave");
        SelectTab("tasks");
        await Task.Delay(350);
        All<TextBox>(current!).First().Text = "New";
        Click(Labeled("Add"));
        UpdateLayout();
        Assert(store.Load().Tasks.Last().Text == "New","add");
        var task = All<CheckBox>(current!).Last();
        task.IsChecked = true;
        task.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Assert(store.Load().Tasks.Last().Done,"complete");
        Click(All<Button>(current!).Last(b => b.ToolTip as string == "Delete"));
        Assert(store.Load().Tasks.Count == 2,"remove");
        SelectTab("timer");
        await Task.Delay(350);
        Click(Labeled("Stopwatch"));
        Click(clockAction!);
        await Task.Delay(210);
        Assert(stopwatch.ElapsedMilliseconds >= 180,"stopwatch");
        Click(clockAction!);
        UpdateLayout();
        Click(Labeled("Reset"));
        Assert(stopwatch.ElapsedTicks == 0 && !clockTimer.IsEnabled,"reset");
        OpenSettings();
        await Task.Delay(350);
        Click(Labeled("Русский"));
        Click(Labeled("Choose theme"));
        var popup = System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
            .Select(h => h.RootVisual).Where(v => v != null && v != this)
            .SelectMany(v => All<Button>(v!)).First(b => b.ToolTip as string == "Dark");
        Click(popup);
        Click(Labeled("Save"));
        Assert(!settings && Pref.Lang == "ru" && store.Load().Settings.Theme == "dark","save theme and language offline");
        Width = 640;
        Height = 520;
        await Task.Delay(350);
        Assert(ActualWidth == 640 && ActualHeight == 520,"large window");
        if (windows)
        {
            AttachWindows();
            Assert(tray?.Visible == true && tray.ContextMenuStrip?.Items.Count == 4,"Windows tray");
            Toggle();
            Assert(!IsVisible,"hide");
            Reveal();
            Assert(IsVisible && WindowState == WindowState.Normal,"restore");
            exiting = true;
        }
        using var sensor = new SystemMonitor();
        sensor.Sample(Preferences.Metrics);
        await Task.Delay(350);
        var values = sensor.Sample(Preferences.Metrics);
        Console.WriteLine("Sensors: " + string.Join(", ", values.Select(x => x.Key + "=" + (x.Value?.ToString("F1") ?? "n/a"))));
        Assert(values["cpu"] != null && values["ram"] != null && values["disk"] != null,"Windows counters");
    }
}
