using System.Globalization;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Side = System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    (string,string) Condition(int code) => code switch
    {
        0 => ("☀", T("Ясно","Clear")), 1 or 2 => ("⛅", T("Переменная облачность","Partly cloudy")),
        3 => ("☁", T("Пасмурно","Overcast")), 45 or 48 => ("≋", T("Туман","Fog")),
        >=51 and <=57 => ("☂", T("Морось","Drizzle")),
        >=61 and <=67 or >=80 and <=82 => ("☂", T("Дождь","Rain")),
        >=71 and <=77 or 85 or 86 => ("❄", T("Снег","Snow")),
        >=95 => ("ϟ", T("Гроза","Thunderstorm")), _ => ("·", T("Нет данных","No data"))
    };
    FrameworkElement WeatherView()
    {
        if (Pref.Lat == null) return Empty(T("Укажите город","Choose a city"), NameOf("settings"),OpenSettings);
        if (cache.Weather == null) return Waiting();
        var weather = cache.Weather.Data;
        var root = new Grid { MaxWidth = 960 };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(.38,GridUnitType.Star), MinHeight=25, MaxHeight=68 });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(.68,GridUnitType.Star), MinHeight=44, MaxHeight=150 });
        var hero = Columns(0, -1);
        hero.HorizontalAlignment = HorizontalAlignment.Center;
        var temp = Text($"{weather.Temperature:+0;-0;0}°", 32, bold:true);
        temp.Margin = new(5,0,12,0);
        Add(hero, temp, 0);
        var city = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var (glyph, name) = Condition(weather.Code);
        var title = Text(weather.City, 14, bold:true);
        title.ToolTip = weather.City;
        city.Children.Add(title);
        city.Children.Add(Text(glyph + "  " + name,11.5));
        city.Children.Add(Text(T("Ощущается как ","Feels like ") + $"{weather.Feels:+0;-0;0}°",11,"Muted"));
        foreach (TextBlock line in city.Children) line.TextAlignment = TextAlignment.Center;
        Add(hero, city, 1);
        Add(root, Card(hero), 0);
        var details = Text($"{weather.Wind:F1} " + T("м/с","m/s") + $"    ·    {weather.Humidity:F0}%    ·    {weather.Pressure:F0} "
            + T("мм рт. ст.","mmHg"), 11, "Muted");
        details.HorizontalAlignment = HorizontalAlignment.Center;
        Add(root, details, 0, 1);
        var forecast = new UniformGrid { Rows = 1 };
        foreach (var day in weather.Days)
        {
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var (symbol, condition) = Condition(day.Code);
            var legend = Text(day.Date.ToString("ddd", CultureInfo.GetCultureInfo(T("ru-RU","en-US"))) + "   " + symbol, 11, "Muted");
            legend.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(legend);
            column.Children.Add(Text($"{day.High:0}° / {day.Low:0}°", 12, bold:true));
            foreach (TextBlock line in column.Children) line.TextAlignment = TextAlignment.Center;
            var cell = Card(column, "Field", 2);
            cell.ToolTip = condition;
            cell.Margin = new(2);
            forecast.Children.Add(cell);
        }
        Add(root, forecast, 0, 2);
        // Keep the main reading and forecast proportional on both short and tall screens.
        root.SizeChanged += (_,_) =>
        {
            double scale = Math.Clamp(Math.Min(root.ActualWidth/300,root.ActualHeight/187),1,2.1);
            temp.FontSize = 32*scale;
            title.FontSize = 14*scale;
            details.FontSize = 11*scale;
            foreach (TextBlock line in city.Children.OfType<TextBlock>().Skip(1)) line.FontSize = 11*scale;
            foreach (Border cell in forecast.Children)
            {
                var lines = ((StackPanel)cell.Child).Children;
                ((TextBlock)lines[0]).FontSize = 11*scale;
                ((TextBlock)lines[1]).FontSize = 12*scale;
            }
        };
        return root;
    }

    FrameworkElement NotesView()
    {
        var box = new TextBox
        {
            Text = profile.Notes, FontSize = 14, Padding = new(9,7,9,7), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = B("Card"),
            BorderBrush = Brushes.Transparent, UndoLimit = 100
        };
        AutomationProperties.SetName(box, NameOf("notes"));
        box.TextChanged += (_, _) => { profile.Notes = box.Text; SaveSoon(); };
        box.LostKeyboardFocus += (_, _) => { if (saveTimer.IsEnabled) Save(); };
        return box;
    }

    bool pendingOnly;
    FrameworkElement TasksView()
    {
        var root = new DockPanel();
        var head = Columns(-1, 34);
        head.Margin = new(0,2,0,5);
        var input = new TextBox { Height = 30 };
        var hint = Text(T("Новая задача","New task"), 12,"Muted");
        hint.Margin = new(9,0,0,0);
        hint.IsHitTestVisible = false;
        AutomationProperties.SetName(input,hint.Text);
        Add(head, input, 0);
        Add(head, hint, 0);
        input.TextChanged += (_,_) => hint.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        var list = new StackPanel();
        var scroll = Scroll(list);
        var removed = new Stack<(int Index,Todo Item)>();
        var tools = Columns(-1,0);
        var filter = Check(T("Только активные","Pending only"),Pref.TaskTools && pendingOnly);
        var undo = ActionButton(T("Вернуть","Undo"),tip:T("Вернуть удалённую задачу","Restore deleted task"));
        if (Pref.TaskTools)
        {
            filter.Click += (_,_) => { pendingOnly = filter.IsChecked == true; Draw(); };
            undo.Click += (_,_) =>
            {
                if (!removed.TryPop(out var entry)) return;
                profile.Tasks.Insert(entry.Index,entry.Item);
                if (entry.Item.Done) { pendingOnly = false; filter.IsChecked = false; }
                Save();
                Draw();
            };
            Add(tools,filter,0);
            Add(tools,undo,1);
        }
        void Draw()
        {
            undo.Visibility = removed.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            list.Children.Clear();
            if (profile.Tasks.Count == 0)
                list.Children.Add(Empty(T("Список пуст","No tasks yet")));
            for (int i = 0; i < profile.Tasks.Count; i++)
            {
                int index = i;
                var todo = profile.Tasks[i];
                if (Pref.TaskTools && pendingOnly && todo.Done) continue;
                var row = Columns(-1, 30);
                var title = Text(todo.Text,12.5);
                title.TextWrapping = TextWrapping.Wrap;
                var box = new CheckBox { Content = title, IsChecked = todo.Done };
                void StyleTask(bool done)
                {
                    title.TextDecorations = done ? TextDecorations.Strikethrough : null;
                    title.Foreground = B(done ? "Muted" : "Ink");
                }
                StyleTask(todo.Done);
                box.Click += (_, _) =>
                {
                    bool done = box.IsChecked == true;
                    profile.Tasks[index] = todo with { Done = done };
                    StyleTask(done);
                    Save();
                    if (Pref.TaskTools && pendingOnly) Draw();
                };
                Add(row, box, 0);
                Add(row, Tool("\uE74D", T("Удалить","Delete"), () =>
                {
                    if (Pref.TaskTools) removed.Push((index,profile.Tasks[index]));
                    profile.Tasks.RemoveAt(index);
                    Save();
                    Draw();
                }), 1);
                list.Children.Add(row);
            }
            if (list.Children.Count == 0)
                list.Children.Add(Empty(T("Все задачи выполнены","All tasks completed")));
        }
        void Insert()
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            profile.Tasks.Add(new(input.Text.Trim(),false));
            input.Clear();
            Save();
            Draw();
            scroll.ScrollToEnd();
            input.Focus();
        }
        input.KeyDown += (_,e) => { if (e.Key == Key.Enter) { e.Handled = true; Insert(); } };
        Add(head, Tool("\uE710", T("Добавить","Add"), Insert), 1);
        Dock(root, head, Side.Top);
        if (Pref.TaskTools) Dock(root,tools,Side.Top);
        root.Children.Add(scroll);
        Draw();
        return root;
    }

    CancellationTokenSource? monitorCts;
    FrameworkElement SystemView()
    {
        if (Pref.MetricsShown.Length == 0)
            return Empty(T("Выберите показатели","Choose metrics"),NameOf("settings"),OpenSettings);
        var bars = new Dictionary<string, (TextBlock label,ScaleTransform progress)>();
        var list = new UniformGrid { Columns = 1 };
        foreach (var key in Pref.MetricsShown)
        {
            var row = Columns(84,-1,66);
            Add(row, Text(NameOf(key), 12, bold:true), 0);
            var track = Card(new Grid(), "Line",0);
            track.Height = 6;
            var progress = new ScaleTransform(0,1);
            track.Child = new Border { Background = B("Ink"), CornerRadius = new(3), RenderTransform = progress };
            Add(row,track,1);
            var label = Text("—", 11.5, "Muted");
            label.TextAlignment = TextAlignment.Right;
            Add(row,label,2);
            list.Children.Add(row);
            bars[key] = (label,progress);
        }
        resumeMonitor = token => MonitorLoop(bars,token);
        StartMonitor();
        return list;
    }

    async Task MonitorLoop(Dictionary<string, (TextBlock label,ScaleTransform progress)> bars, CancellationToken token)
    {
        using var monitor = new SystemMonitor();
        var keys = bars.Keys.ToArray();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var values = await Task.Run(() => monitor.Sample(keys), token);
                token.ThrowIfCancellationRequested();
                foreach (var (key, value) in values)
                {
                    var (label, bar) = bars[key];
                    label.Text = value == null ? T("нет данных","no data") : $"{value:0}%";
                    if (SystemParameters.ClientAreaAnimation)
                        bar.BeginAnimation(ScaleTransform.ScaleXProperty,
                            new DoubleAnimation((value ?? 0) / 100, TimeSpan.FromMilliseconds(280))
                            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                    else bar.ScaleX = (value ?? 0) / 100;
                }
                await Task.Delay(2000, token);
            }
        }
        catch (OperationCanceledException) { }
    }
}
