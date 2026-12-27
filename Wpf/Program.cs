global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace DesktopWidget;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (RestartHelper(args) || WidgetUpdate.Recover(args) || WidgetUpdate.Helper(args)) return;
        string? readiness=args.Length>=2 && args[0]=="--update-ready" && Guid.TryParseExact(args[1],"N",out _)
            ? @"Local\DesktopWidget.Ready."+args[1] : null;
        bool portable=args.Contains("--portable");
        string instance=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToUpperInvariant())));
        string folder=WidgetUpdate.ProfilePath(AppContext.BaseDirectory,portable);
        if (readiness==null && WidgetUpdate.Pending(AppContext.BaseDirectory,portable)) return;
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\DesktopWidget.Wpf."+instance, out bool first);
        if (!first) { show.Set(); return; }
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DesktopWidget;component/Styles.xaml", UriKind.Relative) });
        var store = new Storage(folder);
        MainWindow window;
        try
        {
            bool firstRun=store.FirstRun;
            if (firstRun && WidgetUpdate.Beta)
                store.Save(new Profile { Settings=new Preferences { Modules=["dota","fortnite","paint",..Preferences.StandardTabs] } });
            window = new MainWindow(store,firstRun:firstRun);
        }
        catch (Exception ex)
        {
            if(readiness!=null) return;
            MessageBox.Show($"Не удалось открыть виджет. Файлы профиля сохранены.\nCould not open widget. Profile files are intact.\n{ex.Message}",
                "Desktop Widget", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if(readiness!=null)
        {
            void Ready(object? sender,EventArgs e)
            {
                window.ContentRendered-=Ready;
                if(EventWaitHandle.TryOpenExisting(readiness,out var handle))
                    using(handle) handle.Set();
            }
            window.ContentRendered+=Ready;
        }
        var wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
            app.Dispatcher.InvokeAsync(window.Reveal), null, Timeout.Infinite, false);
        try { app.Run(window); }
        finally { wait.Unregister(null); }
    }
    static ProcessStartInfo RestartStart()
    {
        string exe=Environment.ProcessPath!;
        return new ProcessStartInfo(exe) { UseShellExecute=false, WorkingDirectory=AppContext.BaseDirectory };
    }

    internal static void ScheduleRestart()
    {
        using var current=Process.GetCurrentProcess();
        var start=RestartStart();
        start.ArgumentList.Add("--widget-restart");
        start.ArgumentList.Add(current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var arg in Environment.GetCommandLineArgs().Skip(1)) start.ArgumentList.Add(arg);
        using var helper=Process.Start(start) ?? throw new InvalidOperationException("Restart helper unavailable.");
    }

    static bool RestartHelper(string[] args)
    {
        if (args.Length==0 || args[0]!="--widget-restart") return false;
        if (args.Length<3 || !int.TryParse(args[1],out int pid) ||
            !long.TryParse(args[2],out long started) || pid==Environment.ProcessId) return true;
        try
        {
            using var parent=Process.GetProcessById(pid);
            if (parent.StartTime.ToUniversalTime().Ticks==started) parent.WaitForExit();
        }
        catch (ArgumentException) { } // The original instance has already exited.
        catch (InvalidOperationException) { }
        var start=RestartStart();
        foreach (var arg in args.Skip(3)) start.ArgumentList.Add(arg);
        using var child=Process.Start(start);
        return true;
    }
}

internal sealed partial class MainWindow
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string className, string? windowName);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    Forms.NotifyIcon? tray;
    System.Drawing.Icon? icon;
    HwndSource? source;
    bool exiting;

    void AttachWindows()
    {
        var handle = new WindowInteropHelper(this).Handle;
        source = HwndSource.FromHwnd(handle);
        source?.AddHook(WindowMessage);
        if (Pref.Theme == "glass") Theme(); else Backdrop();
        int rounded = 2;
        DwmSetWindowAttribute(handle, 33, ref rounded, sizeof(int));
        Pin();
        try
        {
            icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            tray = new Forms.NotifyIcon { Icon = icon ?? System.Drawing.SystemIcons.Application,
                Text = Title, Visible = true };
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Toggle(); };
            BindShortcut(Pref.ViewShortcut,()=>true,ViewWarning);
            TrayMenu();
        }
        catch (Exception)
        {
            tray?.Dispose();
            tray = null;
        }
    }

    void Pin()
    {
        var desktop = FindWindow("Progman", null);
        if (desktop != IntPtr.Zero)
            SetWindowLongPtr(new WindowInteropHelper(this).Handle, -8, desktop);
        Topmost = Pref.Topmost;
    }

    IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled)
    {
        // HwndTarget otherwise strips WS_EX_LAYERED from non-transparent WPF windows.
        if (message==0x007C && wp==ExStyle && (changingViewStyle || viewOnly))
        {
            // Resizing or recreating a render target can remove WS_EX_LAYERED
            // long after the toggle. Preserve new unrelated bits in STYLESTRUCT.
            if(viewOnly && !changingViewStyle && lp!=0)
            {
                int requested=Marshal.ReadInt32(lp,sizeof(int));
                Marshal.WriteInt32(lp,sizeof(int),requested | PassiveStyles);
            }
            handled=true;
            return 0;
        }
        if (message == 0x0218) // WM_POWERBROADCAST
        {
            if (wp == 4) SetSleeping(true); // PBT_APMSUSPEND
            else if (wp == 18 || wp == 7) SetSleeping(false); // automatic / interactive resume
        }
        if (message==0x0312 && hotkeyId!=0 && wp==hotkeyId) // WM_HOTKEY
        {
            handled = true;
            SetViewOnly(!viewOnly);
        }
        if (viewOnly && message==0x0021) { handled=true; return 3; } // MA_NOACTIVATE
        if (viewOnly && message==0x0084) { handled=true; return -1; } // HTTRANSPARENT
        if (message == 0x031D && listening) // WM_CLIPBOARDUPDATE
        {
            uint sequence = GetClipboardSequenceNumber();
            int session = recordingSession;
            Dispatcher.InvokeAsync(() => ReadClip(sequence,session));
        }
        if (message is 0x007E or 0x02E0 || (message == 0x001A && wp.ToInt64() == 47))
            Dispatcher.InvokeAsync(KeepOnScreen); // смена мониторов, DPI или рабочей области
        if (message == 0x0232) // WM_EXITSIZEMOVE
            Dispatcher.InvokeAsync(KeepOnScreen);
        if (message == 0x00A3 && wp == 2) // WM_NCLBUTTONDBLCLK, HTCAPTION
        { handled = true; ToggleMaximized(); }
        if (message == 0x0112)
        {
            long cmd = wp.ToInt64() & 0xFFF0;
            if (cmd == 0xF030) { handled = true; if (WindowState != WindowState.Maximized) ToggleMaximized(); }
            if (cmd == 0xF000 && ((wp.ToInt64() & 15) == 0 ||
                System.Windows.Input.Mouse.LeftButton != System.Windows.Input.MouseButtonState.Pressed)) handled = true;
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    int SnapDistance() => (int)Math.Round(8 * VisualTreeHelper.GetDpi(this).DpiScaleX);

    static int Snap(int value, int low, int high, int distance)
    {
        high = Math.Max(low, high);
        value = Math.Clamp(value, low, high);
        int nearest = value - low <= high - value ? low : high;
        return Math.Abs(value - nearest) <= distance ? nearest : value;
    }

    static void Fit(ref WindowRect r, System.Drawing.Rectangle area, int distance)
    {
        int width = Math.Min(area.Width, r.Right - r.Left), height = Math.Min(area.Height, r.Bottom - r.Top);
        r.Left = Snap(r.Left, area.Left, area.Right - width, distance);
        r.Top = Snap(r.Top, area.Top, area.Bottom - height, distance);
        r.Right = r.Left + width;
        r.Bottom = r.Top + height;
    }

    void Place(WindowRect r) => SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero,
        r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x0014); // без смены фокуса и Z-порядка

    void KeepOnScreen()
    {
        if (shuttingDown || WindowState != WindowState.Normal) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(hwnd, out var r)) return;
        var before = r;
        Fit(ref r, Forms.Screen.FromHandle(hwnd).WorkingArea, 0);
        if (before.Left != r.Left || before.Top != r.Top || before.Right != r.Right || before.Bottom != r.Bottom) Place(r);
        SavePosition();
    }

    bool SavePosition()
    {
        if (WindowState != WindowState.Normal || ActualWidth < MinWidth || ActualHeight < MinHeight)
        {
            return Save();
        }
        Pref.Width = ActualWidth;
        Pref.Height = ActualHeight;
        Pref.X = Left;
        Pref.Y = Top;
        return Save();
    }

    void RestartWidget()
    {
        if (installing || exiting || shuttingDown || !SavePosition()) return;
        try
        {
            Program.ScheduleRestart();
            exiting=true;
            Close();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this,T("Не удалось перезапустить виджет.","Could not restart the widget.")+"\n"+ex.Message,Title);
        }
    }

    void TrayMenu()
    {
        if (tray == null) return;
        var menu = new Forms.ContextMenuStrip();
        viewItem = new Forms.ToolStripMenuItem(T("Только просмотр","View only") +
            (registeredKey.Length==0 ? "" : "   "+registeredKey)) { Checked=viewOnly };
        viewItem.Click += (_,_) => { if (!IsVisible) Reveal(); SetViewOnly(!viewOnly); };
        menu.Items.Add(viewItem);
        menu.Items.Add(T("Выключить новогодний режим","Turn off holiday mode"), null, (_,_) => StopHoliday());
        menu.Items.Add(T("Показать / скрыть", "Show / hide"), null, (_, _) => Toggle());
        menu.Items.Add(T("Обновить", "Refresh"), null, (_, _) => Refresh());
        menu.Items.Add(T("Настройки", "Settings"), null, (_, _) => { SetViewOnly(false); Reveal(); OpenSettings(); });
        menu.Items.Add(T("Перезапуск","Restart"),null,(_,_) => RestartWidget());
        menu.Items.Add(T("Выход", "Quit"), null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip?.Dispose();
        tray.ContextMenuStrip = menu;
    }

    public void Reveal()
    {
        if (viewOnly) return;
        Show();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Pin();
        Activate();
        KeepOnScreen();
    }
    void Toggle()
    {
        if (viewOnly) { SetViewOnly(false); return; }
        if (!IsVisible || WindowState == WindowState.Minimized) Reveal();
        else if (tray == null) Close();
        else { SavePosition(); Hide(); }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!exiting && tray != null && !shuttingDown)
        {
            e.Cancel = true;
            if (viewOnly) return;
            SavePosition();
            Hide();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        shuttingDown = true;
        SyncPresentation();
        deadlineTimer.Stop();
        if (hotkeyId!=0 && source!=null) UnregisterHotKey(source.Handle,hotkeyId);
        Listen();
        snow.Enabled = false;
        shutdown.Cancel();
        reminderTimer.Stop();
        refreshTimer.Stop();
        clockTimer.Stop();
        saveTimer.Stop();
        source?.RemoveHook(WindowMessage);
        if (tray != null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        icon?.Dispose();
        SavePosition();
        base.OnClosed(e);
    }
}
