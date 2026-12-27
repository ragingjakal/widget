using System.Windows.Controls.Primitives;
using System.Windows.Shapes;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    readonly HashSet<string> loading = new(), errors = new();
    int generation;
    Action? refreshCatalog;
    bool cacheFailed;

    Action? refreshModule;
    CancellationTokenSource? moduleWork;

    void Refresh()
    {
        if (offline || shuttingDown || !VisualActive) return;
        lastVisualFetch = Environment.TickCount64;
        refreshModule?.Invoke();
        var p = Pref.Copy();
        if (p.Modules.Contains("currency") || settings)
            Fetch("currency", Feed.Currency, v => { cache.Currency = v; if (VisualActive) refreshCatalog?.Invoke(); });
        if (p.Modules.Contains("crypto")) Fetch("crypto", Feed.Crypto, v => cache.Crypto = v);
        if (p.Modules.Contains("weather") && p.Lat != null && p.Lon != null)
            Fetch("weather", token => Feed.Forecast(p, token), v => cache.Weather = v);
        if (active == "currency" && chart != null && !settings) LoadChart(chart);
    }

    async void Fetch<TData>(string key, Func<CancellationToken,Task<TData>> request, Action<Snapshot<TData>> assign)
    {
        if (offline || !loading.Add(key)) return;
        int version = generation;
        UpdateStatus();
        try
        {
            var result = await Task.Run(() => request(shutdown.Token), shutdown.Token);
            if (version != generation || shuttingDown) return;
            assign(new(DateTimeOffset.Now, result));
            errors.Remove(key);
            try { store.SaveCache(cache); cacheFailed = false; }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { cacheFailed = true; }
        }
        catch (Exception)
        {
            if (version != generation || shuttingDown) return;
            errors.Add(key);
        }
        finally { if (version == generation) loading.Remove(key); }
        if (!VisualActive) { repaintOnReturn = true; return; }
        if (!settings && key == CurrentFeed && (active=="weather" || chart==null)) ShowPage();
        else UpdateStatus();
    }

    string CurrentFeed => active == "currency" && chart != null ? "history:" + chart : active;
    void UpdateStatus()
    {
        var key = CurrentFeed;
        DateTimeOffset? updated = key switch
        {
            "currency" => cache.Currency?.Updated, "crypto" => cache.Crypto?.Updated,
            "weather" => cache.Weather?.Updated, _ => chart != null ? cache.Charts.GetValueOrDefault(chart)?.Updated : null
        };
        bool error = errors.Contains(key);
        string info = settings ? "" : loading.Contains(key) ? T("Обновление…","Updating…") :
            error ? T("Нет обновления","Update failed") + (updated?.LocalDateTime.ToString(" · dd.MM HH:mm") ?? "") :
            updated != null ? (key == "currency" ? T("ЦБ РФ","CBR") + " · " + cache.Currency!.Data.Date :
                T("Обновлено","Updated")) + updated.Value.LocalDateTime.ToString(" · HH:mm") : "";
        if (!settings && cacheFailed && updated != null) info = T("Кеш не сохранён","Cache not saved");
        if (viewOnly) info = T("◉  Только просмотр","◉  View only");
        status.Text = info;
        status.Foreground = B(error || cacheFailed ? "Warning" : "Muted");
        status.Visibility = info.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    FrameworkElement Empty(string message, string? action = null, Action? click = null)
    {
        var block = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var description = Text(message, 12, "Muted");
        description.TextWrapping = TextWrapping.Wrap;
        description.TextAlignment = TextAlignment.Center;
        description.Margin = new(8);
        block.Children.Add(description);
        if (action != null && click != null)
        {
            var b = ActionButton(action, click);
            b.Background = B("Field");
            b.HorizontalAlignment = HorizontalAlignment.Center;
            block.Children.Add(b);
        }
        return block;
    }
    FrameworkElement Waiting() => errors.Contains(CurrentFeed) ?
        Empty(T("Не удалось получить данные","Data unavailable"),T("Повторить","Retry"), Refresh) :
        Empty(T("Загрузка…","Loading…"));

    string QuoteName(Quote q) => Pref.Lang == "en" && !string.IsNullOrWhiteSpace(q.En) ? q.En : q.Name;
    FrameworkElement QuoteRow(string code, string name, string price, string delta, double diff, Action? click)
    {
        var row = Columns(0, -1, 0, 0);
        var badge = Card(Text(code, 11, bold:true), "Field", 0);
        badge.Padding = new(6,3,6,3);
        badge.VerticalAlignment = VerticalAlignment.Center;
        Add(row, badge, 0);
        var description = Text(name, 10.5, "Muted");
        description.Margin = new(6,0,4,0);
        Add(row, description, 1);
        var amount = Text(price, 13, bold:true);
        Add(row, amount, 2);
        var change = Text(delta, 11, diff > 0 ? "Gain" : diff < 0 ? "Loss" : "Muted", true);
        change.Margin = new(5,0,0,0);
        change.MinWidth = 48;
        change.TextAlignment = TextAlignment.Right;
        Add(row, change, 3);
        row.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        row.VerticalAlignment = VerticalAlignment.Center;
        row.ToolTip = $"{code} · {name}  {price}  {delta}";
        row.SizeChanged += (_,_) =>
        {
            bool stacked = row.ActualWidth < 306;
            Grid.SetRow(description,stacked ? 1 : 0);
            Grid.SetColumn(description,stacked ? 0 : 1);
            Grid.SetColumnSpan(description,stacked ? 4 : 1);
            double size = Math.Clamp(row.ActualWidth/330,1,1.55);
            ((TextBlock)badge.Child).FontSize = 11*size;
            description.FontSize = 11*size;
            amount.FontSize = 14*size;
            change.FontSize = 11*size;
        };
        if (click == null) { row.Margin = new(3,0,3,0); return row; }
        var b = ActionButton(row, click, name + " · " + T("Свечной график", "Candlestick chart"));
        b.Padding = new(3,1,3,1);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return b;
    }

    static FrameworkElement Rows(IEnumerable<FrameworkElement> elements, int minHeight)
    {
        var grid = new UniformGrid { Columns = 1 };
        foreach (var item in elements)
        {
            item.MinHeight = Math.Max(32,minHeight);
            item.Margin = new(3,2,3,2);
            grid.Children.Add(item);
        }
        grid.VerticalAlignment = VerticalAlignment.Center;
        var scroll = Scroll(grid);
        scroll.SizeChanged += (_,_) =>
        {
            int columns = Math.Clamp((int)(scroll.ActualWidth/365),1,Math.Max(1,Math.Min(3,grid.Children.Count/3)));
            grid.Columns = columns;
            grid.MaxWidth = 560*columns;
            int lines = (grid.Children.Count+columns-1)/columns;
            grid.MinHeight = Math.Min(68*lines, Math.Max(36*lines,scroll.ActualHeight-1));
        };
        return scroll;
    }

    FrameworkElement RatesView()
    {
        if (cache.Currency == null) return Waiting();
        var quotes = cache.Currency.Data.Rows.ToDictionary(q => q.Code);
        var rows = Pref.Currencies.Where(quotes.ContainsKey).Select(k => quotes[k]).ToArray();
        if (rows.Length == 0) return Empty(T("Валюты не выбраны","No currencies selected"),NameOf("settings"),OpenSettings);
        return Rows(rows.Select(q => QuoteRow(q.Nominal > 1 ? $"{q.Nominal} {q.Code}" : q.Code,
            QuoteName(q), $"{q.Value:F2} ₽", $"{q.Diff:+0.00;-0.00;0.00}", q.Diff, () =>
            {
                chart = q.Code;
                ShowPage(1);
            })), 27);
    }

    FrameworkElement CryptoView()
    {
        if (cache.Crypto == null) return Waiting();
        string CoinName(string code) => code switch
        {
            "BTC" => "Bitcoin", "ETH" => "Ethereum", "SOL" => "Solana",
            "XRP" => "XRP", "BNB" => "BNB", "DOGE" => "Dogecoin", _ => "Toncoin"
        };
        return Rows(cache.Crypto.Data.Select(p =>
        {
            var row = QuoteRow(p.Code, CoinName(p.Code),
            "$" + p.Value.ToString(p.Value >= 1 ? "N2" : "F4"),
            $"{p.Change:+0.0;-0.0;0.0}%", p.Change, null);
            void Open() { chart = p.Code; ShowPage(1); }
            row.Focusable = true;
            row.Cursor = System.Windows.Input.Cursors.Hand;
            ((Grid)row).Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => Open();
            row.KeyDown += (_, e) =>
            {
                if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)
                {
                    e.Handled = true;
                    Open();
                }
            };
            return row;
        }), 24);
    }

    void LoadChart(string code)
    {
        var quote = cache.Currency?.Data.Rows.FirstOrDefault(q => q.Code == code);
        if (quote == null) return;
        Fetch("history:" + code, token => Feed.History(quote.Id, token), v => cache.Charts[code] = v);
    }

    FrameworkElement ChartView(string code)
    {
        var parent = new DockPanel();
        var top = Columns(0, -1, 0);
        Add(top, Tool("\uE72B", T("Назад", "Back"), () => { chart = null; ShowPage(-1); }), 0);
        Add(top, Text(code + "  /  " + T("30 дней","30 days"), 12, bold:true), 1);
        Dock(parent, top, System.Windows.Controls.Dock.Top);
        if (!cache.Charts.TryGetValue(code, out var saved))
        {
            parent.Children.Add(Waiting());
            return parent;
        }
        var points = saved.Data;
        double low = points.Min(p => p.Value), high = points.Max(p => p.Value);
        var readout = Text($"{points[^1].Value:F2} ₽", 14, bold:true);
        Add(top, readout, 2);
        var footer = Columns(0, -1, 0);
        footer.Margin = new(3,0,3,2);
        Add(footer, Text(points[0].Date.ToString("dd.MM"),10,"Muted"), 0);
        var range = Text($"{low:F2} — {high:F2} ₽", 10.5, "Muted");
        range.HorizontalAlignment = HorizontalAlignment.Center;
        Add(footer, range, 1);
        Add(footer, Text(points[^1].Date.ToString("dd.MM"),10,"Muted"), 2);
        Dock(parent, footer, System.Windows.Controls.Dock.Bottom);
        var canvas = new Canvas { Margin = new(5,8,5,8), Background = Brushes.Transparent };
        parent.Children.Add(canvas);
        Point PointAt(int i) => new(i * canvas.ActualWidth / (points.Length - 1),
            canvas.ActualHeight * (high == low ? .5 : (high - points[i].Value)/(high - low)));
        var marker = new Ellipse { Width = 7, Height = 7, Fill = B("Ink") };
        canvas.SizeChanged += (_, _) =>
        {
            canvas.Children.Clear();
            for (int i = 0; i <= 3; i++)
            {
                double y = i * canvas.ActualHeight / 3;
                canvas.Children.Add(new Line { X2 = canvas.ActualWidth, Y1 = y, Y2 = y, Stroke = B("Line") });
            }
            var line = new Polyline { Stroke = B("Ink"), StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round };
            for (int i = 0; i < points.Length; i++) line.Points.Add(PointAt(i));
            canvas.Children.Add(line);
            canvas.Children.Add(marker);
            Highlight(points.Length - 1);
        };
        void Highlight(int i)
        {
            var at = PointAt(i);
            Canvas.SetLeft(marker, at.X - 3.5);
            Canvas.SetTop(marker, at.Y - 3.5);
            readout.Text = $"{points[i].Value:F2} ₽";
        }
        canvas.MouseMove += (_, e) =>
        {
            int i = (int)Math.Round(e.GetPosition(canvas).X * (points.Length - 1) / Math.Max(1, canvas.ActualWidth));
            i = Math.Clamp(i, 0, points.Length - 1);
            Highlight(i);
            range.Text = points[i].Date.ToString("dd.MM.yyyy");
        };
        canvas.MouseLeave += (_, _) => { Highlight(points.Length-1); range.Text = $"{low:F2} — {high:F2} ₽"; };
        return parent;
    }
}
