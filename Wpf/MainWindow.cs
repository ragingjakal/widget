using System.IO;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow : Window
{
    readonly Storage store;
    Profile profile;
    Preferences Pref => profile.Settings;
    Cache cache;
    readonly CancellationTokenSource shutdown = new();
    readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMinutes(10) };
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly DispatcherTimer clockTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly Grid stage = new() { ClipToBounds = true };
    readonly Grid dock = new();
    readonly Grid header = new();
    readonly Border panel = new() { CornerRadius = new(13), Padding = new(8,5,8,5) };
    readonly TextBlock status = new() { FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Dictionary<string,Button> tabs = new();
    bool shuttingDown, failedSave, settings;
    string active;
    string? chart;
    FrameworkElement? current;
    int pageVersion;
    readonly bool offline;

    public MainWindow(Storage store, bool offline = false, bool firstRun = false)
    {
        this.store = store;
        this.offline = offline;
        profile = store.Load();
        cache = store.LoadCache();
        if (cache.Weather?.Data.City != Pref.City) cache.Weather = null;
        active = Pref.Modules[0];
        Title = "Desktop Widget";
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0),
            CaptionHeight = 0, UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0)
        });
        MinWidth = 280;
        MinHeight = 260;
        FontFamily = new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#Inter, Segoe UI");
        FontSize = 12;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Fixed);
        DpiChanged += (_,_) => { InvalidateMeasure(); ResizeLayout(); };
        ApplyGeometry();
        var shell = new Grid { Margin = new(9,6,9,8) };
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(39) });
        shell.RowDefinitions.Add(new RowDefinition());
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.Children.Add(header);
        panel.Child = stage;
        Grid.SetRow(panel, 1);
        shell.Children.Add(panel);
        Theme();
        BuildNavigation(shell);
        tabBar.SizeChanged += (_,_) =>
        {
            if (tabBar.ActualHeight > 0) snow.PanelDepth = tabBar.ActualHeight*chromeScale.ScaleY+8;
        };
        Grid.SetRowSpan(snow,3);
        snow.Margin = new(-9,-6,-9,-8);
        shell.Children.Add(snow);
        PreviewMouseMove += (_, e) =>
        {
            if (!viewOnly && snow.Running && e.LeftButton == MouseButtonState.Released)
                snow.Sweep(e.GetPosition(snow));
            else snow.Release();
        };
        MouseLeave += (_,_) => snow.Release();
        PreviewMouseDown += (_,e) =>
        {
            snow.Release();
            if (snow.Covered(e.GetPosition(snow))) e.Handled = true;
        };
        Grid.SetRowSpan(glassOutline,3);
        glassOutline.Margin = new(-9,-6,-9,-8);
        shell.Children.Add(glassOutline);
        Content = shell;
        SetupResize();
        SetupHeaderDrag();
        reminderTimer.Tick += (_, _) => CheckReminders();
        PreviewKeyDown += Hotkey;
        PreviewGotKeyboardFocus += (_,e) => { if (viewOnly) e.Handled = true; };
        SizeChanged += (_, _) => ResizeLayout();
        saveTimer.Tick += (_, _) => Save();
        clockTimer.Tick += (_, _) => Tick();
        deadlineTimer.Tick += (_, _) => CheckDeadline();
        SetupLifecycle();
        refreshTimer.Tick += (_, _) => Refresh();
        SourceInitialized += (_, _) =>
        {
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(BoundsMessage);
            if (!offline) AttachWindows();
        };
        Loaded += (_, _) =>
        {
            SyncPresentation();

            RenderShell();
            ShowPage();
            if (firstRun && !offline && Pref.City.Length==0 && Pref.Lat is null) _=LocateCity();
            KeepOnScreen();
            Listen();
            CheckReminders();
            if (!offline) { Refresh(); _=CheckChannel(); }
        };
    }

    void ApplyGeometry()
    {
        Width = Pref.Width;
        Height = Pref.Height;
        Left = Pref.X ?? (SystemParameters.WorkArea.Right - Width - 22);
        Top = Pref.Y ?? 36;
        Topmost = Pref.Topmost;
    }

    (int x, int y) Edge(Point p)
    {
        const double grip = 6;
        if (WindowState != WindowState.Normal || p.Y < 0 || p.Y >= grip || p.X < 0 || p.X >= ActualWidth) return default;
        if (p.X < grip) return (-1, -1);
        return p.X >= ActualWidth - grip ? (1, -1) : default;
    }
    void SetupResize()
    {
        (int x, int y) drag = default;
        Point origin = default;
        WindowRect bounds = default;
        System.Drawing.Rectangle area = default;
        DpiScale dpi = default;
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            var edge = Edge(e.GetPosition(this));
            if (edge == default || !CaptureMouse()) return;
            drag = edge;
            origin = PointToScreen(e.GetPosition(this));
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (!GetWindowRect(hwnd, out bounds)) { ReleaseMouseCapture(); return; }
            area = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            dpi = VisualTreeHelper.GetDpi(this);
            e.Handled = true;
        };
        QueryCursor += (_, e) =>
        {
            var edge = drag == default ? Edge(e.GetPosition(this)) : drag;
            if (edge == default) return;
            e.Cursor = edge.x == 0 ? Cursors.SizeNS : edge.y == 0 ? Cursors.SizeWE :
                edge.x == edge.y ? Cursors.SizeNWSE : Cursors.SizeNESW;
            e.Handled = true;
        };
        PreviewMouseMove += (_, e) =>
        {
            if (drag == default) return;
            if (e.LeftButton != MouseButtonState.Pressed) { ReleaseMouseCapture(); return; }
            var delta = PointToScreen(e.GetPosition(this)) - origin;
            // Неподвижный край остаётся на месте, прилипает только перетаскиваемый.
            int Resize(int edge, int anchor, int direction, double offset, int limit,
                double min, double scale)
            {
                if (direction == 0) return edge;
                int available = direction * (limit - anchor);
                int minimum = (int)Math.Ceiling(min * scale);
                int maximum = Math.Max(minimum, available);
                int size = direction * (edge + (int)Math.Round(offset) - anchor);
                if (available == maximum && size >= available - SnapDistance()) size = available;
                return anchor + direction * Math.Clamp(size, minimum, maximum);
            }
            var r = bounds;
            if (drag.x < 0) r.Left = Resize(r.Left, r.Right, -1, delta.X, area.Left, MinWidth, dpi.DpiScaleX);
            if (drag.x > 0) r.Right = Resize(r.Right, r.Left, 1, delta.X, area.Right, MinWidth, dpi.DpiScaleX);
            if (drag.y < 0) r.Top = Resize(r.Top, r.Bottom, -1, delta.Y, area.Top, MinHeight, dpi.DpiScaleY);
            if (drag.y > 0) r.Bottom = Resize(r.Bottom, r.Top, 1, delta.Y, area.Bottom, MinHeight, dpi.DpiScaleY);
            Place(r);
            e.Handled = true;
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (drag == default) return;
            e.Handled = true;
            ReleaseMouseCapture();
        };
        LostMouseCapture += (_, _) =>
        {
            if (drag == default || IsMouseCaptured) return;
            drag = default;
            Mouse.UpdateCursor();
            Dispatcher.InvokeAsync(KeepOnScreen);
        };
    }

    void SetupHeaderDrag()
    {
        header.Background = Brushes.Transparent;
        // Обычный захват ЛКМ не запускает системный цикл перемещения и Aero Snap.
        Point anchor = default;
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { ToggleMaximized(); e.Handled = true; return; }
            if (WindowState != WindowState.Normal || e.LeftButton != MouseButtonState.Pressed || !header.CaptureMouse()) return;
            anchor = e.GetPosition(this);
            e.Handled = true;
        };
        header.MouseMove += (_, e) =>
        {
            if (!header.IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed) { header.ReleaseMouseCapture(); return; }
            var cursor = System.Windows.Forms.Cursor.Position;
            var area = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (!GetWindowRect(hwnd, out var r)) return;
            int width = r.Right - r.Left, height = r.Bottom - r.Top;
            r.Left = cursor.X - (int)Math.Round(anchor.X * dpi.DpiScaleX);
            r.Top = cursor.Y - (int)Math.Round(anchor.Y * dpi.DpiScaleY);
            r.Right = r.Left + width;
            r.Bottom = r.Top + height;
            Fit(ref r, area, SnapDistance());
            Place(r);
            e.Handled = true;
        };
        header.MouseLeftButtonUp += (_, e) =>
        {
            if (!header.IsMouseCaptured) return;
            header.ReleaseMouseCapture();
            e.Handled = true;
        };
        header.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource == header) Dispatcher.InvokeAsync(KeepOnScreen);
        };
    }

    void Hotkey(object sender, KeyEventArgs e)
    {
        if (viewOnly) { e.Handled=true; return; }
        if (e.SystemKey == Key.Enter && Keyboard.Modifiers == ModifierKeys.Alt)
        { ToggleMaximized(); e.Handled = true; return; }
        if (e.Key == Key.F5) { Refresh(); e.Handled = true; return; }
        if (e.Key == Key.Escape)
        {
            if (settings) CloseSettings();
            else if (chart != null) { chart = null; ShowPage(-1); }
            return;
        }
        if (settings || Keyboard.FocusedElement is TextBox || e.Key is not (Key.Left or Key.Right)) return;
        int direction = e.Key == Key.Right ? 1 : -1;
        int count = Pref.Modules.Length;
        SelectTab(Pref.Modules[(Array.IndexOf(Pref.Modules, active) + count + direction) % count], direction);
        e.Handled = true;
    }

    void SaveSoon()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    bool Save()
    {
        saveTimer.Stop();
        try { store.Save(profile); failedSave = false; return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (!failedSave)
                MessageBox.Show(T("Не удалось записать профиль. Проверьте доступ к папке.",
                    "Could not write your profile. Check folder permissions.") + "\n" + store.Folder, Title);
            failedSave = true;
            return false;
        }
    }

    string T(string ru, string en) => Pref.Lang == "en" ? en : ru;
    string NameOf(string key) => key switch
    {
        "fortnite" => "Fortnite", "paint" => T("Рисование","Paint"),
        "currency" => T("Валюты","Rates"), "crypto" => T("Крипто","Crypto"),
        "weather" => T("Погода","Weather"), "notes" => T("Заметки","Notes"),
        "tasks" => T("Задачи","Tasks"), "system" => T("Система","System"),
        "clipboard" => T("Буфер обмена","Clipboard"),
        "json" => "JSON",
        "calculator" => T("Калькулятор","Calculator"),
        "dota" => "Dota 2",
        "network" => T("Сеть","Network"), "reminders" => T("Напоминания","Reminders"),
        "timer" => T("Таймер","Timer"), "cpu" => T("Процессор","CPU"),
        "gpu" => T("Видеокарта","GPU"), "ram" => T("Память","Memory"),
        "disk" => T("Диск C:","Disk C:"), "battery" => T("Батарея","Battery"),
        _ => T("Настройки","Settings")
    };
    static string Glyph(string key) => key switch
    {
        "fortnite" => "\uE719", "paint" => "\uE790",
        "currency" => "\uE9D2", "crypto" => "\uE8C7", "weather" => "\uE706",
        "notes" => "\uE70B", "tasks" => "\uE9D5", "system" => "\uE9D9",
        "json" => "\uE943",
        "calculator" => "\uE8EF",
        "dota" => "\uE7FC",
        "clipboard" => "\uE77F", "network" => "\uE839", "reminders" => "\uE7ED", "timer" => "\uE916", _ => "\uE713"
    };

    static readonly Dictionary<string,SolidColorBrush> paletteBrushes = new();
    static Brush B(string key) => paletteBrushes[key];
    Preferences? preview;
    Preferences Appearance => preview ?? Pref;

    static void SetColor(string key, Color color)
    {
        // WPF freezes application resources. Keep brushes referenced directly by
        // controls mutable, and publish separate copies for DynamicResource.
        if (paletteBrushes.TryGetValue(key,out var brush)) brush.Color = color;
        else paletteBrushes[key] = new SolidColorBrush(color);
        Application.Current.Resources[key] = new SolidColorBrush(color);
    }

    void Theme()
    {
        bool dark = Appearance.Theme != "light";
        void Set(string key, string night, string day)
        {
            SetColor(key,Tint(dark ? night : day));
        }
        string[] names = ["Back","Card","Field","Line","Hover","Ink","Muted"];
        for (int i=0;i<names.Length;i++) Set(names[i],Palettes[Appearance.Theme][i],Palettes["light"][i]);
        Set("Gain","#A8DBBB","#19633D");
        Set("Loss","#FFAAAA","#9F3030");
        Set("Warning","#F6BD81","#8E4B0A");
        Backdrop();
        Foreground = B("Ink");
        panel.BorderThickness = new(1);
    }

    static TextBlock Text(string text, double size = 12, string color = "Ink", bool bold = false) => new()
    {
        Text = text, Foreground = B(color), FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };
    static TextBlock IconText(string glyph, double size = 15, string color = "Ink")
    {
        var t = Text(glyph, size, color);
        t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }
    static Button ActionButton(object content, Action? click = null, string? tip = null, bool primary = false)
    {
        var button = new Button { Content = content, ToolTip = tip, Background = primary ? B("Ink") : Brushes.Transparent,
            Foreground = primary ? B("Back") : B("Ink"), HorizontalContentAlignment = HorizontalAlignment.Center };
        if (tip != null) AutomationProperties.SetName(button, tip);
        if (click != null) button.Click += (_, _) => click();
        return button;
    }
    static Button Tool(string glyph, string name, Action action)
    {
        var b = ActionButton(IconText(glyph, 14, "Muted"), action, name);
        b.Width = 29;
        b.Height = 28;
        return b;
    }
    Border Card(UIElement content, string color = "Field", double padding = 6)
    {
        return new Border
        {
            Background = Appearance.Theme == "glass" && padding > 0 ? Brushes.Transparent : B(color),
            Child = content, CornerRadius = new(8), Padding = new(padding)
        };
    }
    static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false,
        PanningMode = PanningMode.VerticalOnly
    };
    static Grid Columns(params double[] sizes)
    {
        var grid = new Grid();
        foreach (var size in sizes)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = size < 0 ?
                new GridLength(-size, GridUnitType.Star) : size == 0 ? GridLength.Auto : new GridLength(size) });
        return grid;
    }
    static void Add(Grid grid, UIElement child, int col, int row = 0)
    {
        Grid.SetColumn(child, col);
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }
    static void Dock(DockPanel parent, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        parent.Children.Add(child);
    }

    void RenderShell()
    {
        if (status.Parent is Panel oldCaption) oldCaption.Children.Remove(status);
        header.Children.Clear();
        header.ColumnDefinitions.Clear();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(4,0,0,4) };
        heading = Text(NameOf(settings ? "settings" : active), 16, bold:true);
        caption.Children.Add(heading);
        caption.Children.Add(status);
        caption.ToolTip = T("Двойной щелчок или Alt+Enter — развернуть / восстановить",
            "Double-click or Alt+Enter to maximize / restore");
        Add(header, caption, 0);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(Tool("\uE72C", T("Обновить (F5)","Refresh (F5)"), Refresh));
        tools.Children.Add(Tool(settings ? "\uE72B" : Glyph("settings"),
            settings ? T("Назад","Back") : NameOf("settings"), () => { if (settings) CloseSettings(); else OpenSettings(); }));
        tools.Children.Add(Tool("\uE711", tray == null ? T("Выход","Quit") : T("Скрыть","Hide"), Toggle));
        tools.HorizontalAlignment=HorizontalAlignment.Right;
        Add(header,tools,1);
        UpdateStatus();
        dock.Children.Clear();
        dock.ColumnDefinitions.Clear();
        tabs.Clear();
        tabBar.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        if (settings) return;
        foreach (string key in Pref.Modules)
        {
            var button = ActionButton("", () => SelectTab(key), NameOf(key));
            button.Height = 32;
            button.MinWidth = TabPitch - 2;
            button.Padding = new(1);
            button.Margin = new(1,0,1,0);
            dock.ColumnDefinitions.Add(new ColumnDefinition());
            Add(dock, button, tabs.Count);
            tabs[key] = button;
        }
        ResizeLayout();
    }

    TextBlock? heading;
    bool captions;
    void ResizeLayout()
    {
        bool wide = FitNavigation();
        if (settings || tabs.Count == 0) return;
        if (wide == captions && tabs.Values.First().Content is StackPanel) return;
        captions = wide;
        foreach (var (key,b) in tabs)
        {
            bool on = key == active;
            string fg = on ? "Back" : "Muted";
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(IconText(Glyph(key), 15, fg));
            if (wide)
            {
                var name = Text(NameOf(key), 11, fg, true);
                name.Margin = new(5,0,0,0);
                row.Children.Add(name);
            }
            b.Background = on ? B("Ink") : Brushes.Transparent;
            b.Content = row;
        }
    }

    void SelectTab(string key, int direction = 0)
    {
        if (key == active || settings) return;
        if (direction == 0) direction = Array.IndexOf(Pref.Modules, key) > Array.IndexOf(Pref.Modules, active) ? 1 : -1;
        var previous = active;
        active = key;
        chart = null;
        if (heading != null) heading.Text = NameOf(active);
        // Меняем только две кнопки, не пересоздавая панель при каждом щелчке.
        foreach (var id in new[] { previous, active })
        {
            var b = tabs[id];
            b.Background = id == key ? B("Ink") : Brushes.Transparent;
            foreach (TextBlock label in ((StackPanel)b.Content).Children)
                label.Foreground = B(id == key ? "Back" : "Muted");
        }
        tabs[key].BringIntoView();
        if (dock.IsKeyboardFocusWithin) tabs[key].Focus();
        ShowPage(direction);
    }

    void ShowPage(int direction = 0)
    {
        if (Keyboard.FocusedElement is TextBox) Keyboard.ClearFocus();
        pageVersion++;
        refreshModule=null;
        moduleWork?.Cancel();
        moduleWork?.Dispose();
        moduleWork=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        CancelImages(leavingPage:true);
        StopMonitor();
        resumeMonitor = null;
        updateHistory = null;
        refreshReminders = null;
        clockFace = null;
        clockAction = null;
        timerInputs = null;
        FrameworkElement next = settings ? SettingsView() : active switch
        {
            "currency" or "crypto" when chart != null => TradingChartView(chart,active=="crypto"),
            "currency" => RatesView(), "crypto" => CryptoView(),
            "fortnite" => ShopView(), "paint" => PaintView(),
            "weather" => WeatherView(), "notes" => NotesView(),
            "clipboard" => ClipboardView(),
            "json" => JsonEditor(),
            "calculator" => CalculatorView(),
            "dota" => DotaView(),
            "network" => NetworkView(), "reminders" => RemindersView(),
            "tasks" => TasksView(), "system" => SystemView(), _ => TimerView()
        };
        if (settings) next.MaxWidth = 680;
        var old = current;
        current = next;
        // Выходящий элемент остаётся в дереве на время анимации.
        for (int i = stage.Children.Count - 1; i >= 0; i--)
            if (stage.Children[i] != old) stage.Children.RemoveAt(i);
        if (old == null || direction == 0 || !VisualActive || !SystemParameters.ClientAreaAnimation)
        {
            stage.Children.Clear();
            stage.Children.Add(next);
        }
        else
        {
            // RenderTransform не запускает пересчёт компоновки на каждом кадре.
            old.IsHitTestVisible = false;
            stage.Children.Add(next);
            var length = TimeSpan.FromMilliseconds(235);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation Motion(double from, double to) => new(from, to, length)
                { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
            var outgoing = new TranslateTransform();
            double start = (old.RenderTransform as TranslateTransform)?.X ?? 0;
            old.RenderTransform = outgoing;
            outgoing.BeginAnimation(TranslateTransform.XProperty, Motion(start, -direction * 36));
            old.BeginAnimation(OpacityProperty, Motion(old.Opacity, 0));
            var incoming = new TranslateTransform();
            next.RenderTransform = incoming;
            var slide = Motion(direction * 44, 0);
            slide.Completed += (_, _) =>
            {
                if (current != next) return;
                stage.Children.Remove(old);
                next.BeginAnimation(OpacityProperty, null);
                next.RenderTransform = Transform.Identity;
            };
            incoming.BeginAnimation(TranslateTransform.XProperty, slide);
            next.BeginAnimation(OpacityProperty, Motion(0, 1));
        }
        UpdateStatus();
        UpdateClockSchedule();
    }
}
