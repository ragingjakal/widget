using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Side = System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();

    sealed record ClipEntry(string Label, string[]? Paths = null, byte[]? Png = null)
    {
        public long Bytes => Png?.LongLength ?? (long)Label.Length * (Paths == null ? 2 : 4);
    }
    readonly List<ClipEntry> history = new();
    bool listening;
    uint ownSequence;
    int recordingSession;
    Action? updateHistory;
    string clipStatus = "";

    void Listen()
    {
        recordingSession++;
        if (source != null && listening) RemoveClipboardFormatListener(source.Handle);
        listening = false;
        clipStatus = "";
        if (Pref.ClipConsent != true || source == null || Pref.ClipPaused || shuttingDown || sleeping ||
            (!VisualActive && (!Pref.ClipBackground || tray?.Visible != true))) return;
        listening = AddClipboardFormatListener(source.Handle);
        if (!listening) clipStatus = T("Нет доступа к буферу","Clipboard unavailable");
    }

    void Remember(ClipEntry item)
    {
        const long budget = 128L * 1024 * 1024;
        if (item.Bytes > budget) { clipStatus = T("Слишком большой объект","Item too large"); return; }
        history.Insert(0,item);
        long total = 0;
        int n = 0;
        while (n < history.Count && n < 100 && (total += history[n].Bytes) <= budget) n++;
        history.RemoveRange(n, history.Count - n);
        clipStatus = "";
    }

    static bool Excluded(IDataObject data)
    {
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing",false)) return true;
        const string flag = "CanIncludeInClipboardHistory";
        if (!data.GetDataPresent(flag,false)) return false;
        return data.GetData(flag,false) switch
        {
            MemoryStream m => m.ToArray() is [1,0,0,0,..] ? false : true,
            byte[] b => b is not [1,0,0,0,..],
            int i => i != 1,
            _ => true
        };
    }

    // Читаем только стандартные форматы. Не открываем файлы по скопированным путям.
    async void ReadClip(uint sequence, int session)
    {
        if (!listening || session != recordingSession || sequence == ownSequence) return;
        try
        {
            if (sequence != GetClipboardSequenceNumber()) return;
            var data = Clipboard.GetDataObject();
            if (data == null || Excluded(data)) return;
            ClipEntry? item = null;
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToArray();
                if (files.Length > 0) item = new(string.Join("\n",files), files);
            }
            else if (Clipboard.ContainsImage())
            {
                var image = Clipboard.GetImage();
                if (image == null) return;
                if ((long)image.PixelWidth * image.PixelHeight > 32000000)
                {
                    clipStatus = T("Изображение слишком большое","Image too large");
                    updateHistory?.Invoke();
                    return;
                }
                var frozen = new WriteableBitmap(image);
                frozen.Freeze();
                var bytes = await Task.Run(() =>
                {
                    using var stream = new MemoryStream();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(frozen));
                    encoder.Save(stream);
                    return stream.ToArray();
                });
                item = new(T("Изображение ","Image ") + $"{frozen.PixelWidth} × {frozen.PixelHeight}",Png:bytes);
            }
            else if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText();
                if (text.Length > 0) item = new(text);
            }
            if (session != recordingSession || item == null) return;
            Remember(item);
        }
        catch (Exception) { if (session == recordingSession) clipStatus = T("Не удалось прочитать","Read failed"); }
        updateHistory?.Invoke();
    }

    static BitmapImage Decode(byte[] png, int width = 0)
    {
        using var buffer = new MemoryStream(png);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = width;
        bmp.StreamSource = buffer;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    void CopyClip(ClipEntry item)
    {
        try
        {
            if (item.Paths != null)
            {
                var paths = new System.Collections.Specialized.StringCollection();
                paths.AddRange(item.Paths);
                Clipboard.SetFileDropList(paths);
            }
            else if (item.Png != null) Clipboard.SetImage(Decode(item.Png));
            else Clipboard.SetText(item.Label);
            ownSequence = GetClipboardSequenceNumber();
            clipStatus = T("Скопировано","Copied");
        }
        catch (Exception) { clipStatus = T("Ошибка копирования","Copy failed"); }
        updateHistory?.Invoke();
    }

    FrameworkElement ClipboardView()
    {
        var root = new DockPanel();
        var actions = Columns(-1,0,0);
        var search = new TextBox { Height = 26, ToolTip = T("Поиск по тексту и пути","Search text and paths") };
        AutomationProperties.SetName(search,search.ToolTip.ToString()!);
        var hint = Text(T("Поиск","Search"),11,"Muted");
        hint.Margin = new(8,0,0,0);
        hint.IsHitTestVisible = false;
        Add(actions,search,0);
        Add(actions,hint,0);
        Add(actions,Tool(Pref.ClipPaused ? "\uE768" : "\uE769",
            Pref.ClipPaused ? T("Возобновить","Resume") : T("Пауза","Pause"),() =>
            {
                Pref.ClipPaused = !Pref.ClipPaused;
                Listen();
                Save();
                ShowPage();
            }),1);
        Add(actions,Tool("\uE74D",T("Очистить историю","Clear history"),() =>
        {
            if (MessageBox.Show(this,T("Вы уверены, что хотите очистить историю буфера?","Clear widget history?"),Title,
                MessageBoxButton.YesNo,MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            recordingSession++;
            history.Clear();
            clipStatus = "";
            ShowPage();
        }),2);
        Dock(root,actions,Side.Top);
        var statusLine = Text("",10.5,"Muted");
        statusLine.Margin = new(3,3,3,3);
        Dock(root,statusLine,Side.Top);
        var list = new StackPanel();
        var scroll = Scroll(list);
        root.Children.Add(scroll);
        ClipEntry? preview = null;
        void Draw()
        {
            statusLine.Text = $"{history.Count}/100 · " + (Pref.ClipConsent != true ? T("Сбор выключен","Capture off") : Pref.ClipPaused ? T("Пауза","Paused") :
                clipStatus.Length > 0 ? clipStatus : T("Только этот сеанс","This session only"));
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.Children.Clear();
            if (preview != null && history.Contains(preview))
            {
                var entry = preview;
                var nav = Columns(-1,-1);
                Add(nav,ActionButton(T("Назад","Back"),()=>{ preview = null; Draw(); }),0);
                Add(nav,ActionButton(T("Копировать","Copy"),()=>CopyClip(entry),primary:true),1);
                list.Children.Add(nav);
                if (entry.Png != null) list.Children.Add(new Image { Source = Decode(entry.Png,480), MaxHeight = 350 });
                var text = Text(entry.Label,12);
                text.TextWrapping = TextWrapping.Wrap;
                text.Margin = new(5);
                list.Children.Add(text);
                scroll.ScrollToTop();
                return;
            }
            foreach (var item in history.Where(i => i.Label.Contains(search.Text,StringComparison.OrdinalIgnoreCase)))
            {
                var row = Columns(-1,29);
                string title = Pref.HideClips ? (item.Png != null ? item.Label : item.Paths != null ?
                    T("Файлы","Files") : T("Текст","Text")) : item.Label[..Math.Min(item.Label.Length,160)].Replace('\n',' ').Replace('\r',' ');
                var body = Columns(23,-1);
                Add(body,IconText(item.Png != null ? "\uEB9F" : item.Paths != null ? "\uE8B7" : "\uE8D2",13,"Muted"),0);
                Add(body,Text(title,11.5),1);
                var open = ActionButton(body,()=>{ preview = item; Draw(); },T("Просмотр","Preview"));
                open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                open.Background = B("Field");
                open.Padding = new(2);
                Add(row,open,0);
                Add(row,Tool("\uE8C8",T("Копировать","Copy"),()=>CopyClip(item)),1);
                row.Margin = new(0,0,0,3);
                list.Children.Add(row);
            }
            if (list.Children.Count == 0) list.Children.Add(Empty(T("Нет записей","No entries")));
        }
        search.TextChanged += (_,_) => { preview = null; Draw(); };
        updateHistory = Draw;
        Draw();
        return root;
    }
}
