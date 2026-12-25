global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace DesktopWidget;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\DesktopWidget.Wpf.Show.9b40a761", out bool first);
        if (!first) { show.Set(); return; }
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DesktopWidget;component/Styles.xaml", UriKind.Relative) });
        var store = new Storage(args.Contains("--portable") ? Path.Combine(AppContext.BaseDirectory, "Data") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopWidget.Wpf"));
        MainWindow window;
        try { window = new MainWindow(store); }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось открыть виджет. Файлы профиля сохранены.\nCould not open widget. Profile files are intact.\n{ex.Message}",
                "Desktop Widget", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        var wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
            app.Dispatcher.InvokeAsync(window.Reveal), null, Timeout.Infinite, false);
        try { app.Run(window); }
        finally { wait.Unregister(null); }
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
        int rounded = 2;
        DwmSetWindowAttribute(handle, 33, ref rounded, sizeof(int));
        Pin();
        try
        {
            icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            tray = new Forms.NotifyIcon { Icon = icon ?? System.Drawing.SystemIcons.Application,
                Text = "Desktop Widget", Visible = true };
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Toggle(); };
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
        if (message == 0x0232) // WM_EXITSIZEMOVE
            Dispatcher.InvokeAsync(KeepOnScreen);
        if (message == 0x00A3) handled = true; // WM_NCLBUTTONDBLCLK
        if (message == 0x0112)
        {
            long cmd = wp.ToInt64() & 0xFFF0;
            if (cmd == 0xF030 || (cmd == 0xF000 && ((wp.ToInt64() & 15) == 0 ||
                System.Windows.Input.Mouse.LeftButton != System.Windows.Input.MouseButtonState.Pressed))) handled = true;
        }
        return IntPtr.Zero;
    }

    void KeepOnScreen()
    {
        var screen = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        Left = Math.Clamp(Left, screen.Left / dpi.DpiScaleX,
            Math.Max(screen.Left / dpi.DpiScaleX, screen.Right / dpi.DpiScaleX - ActualWidth));
        Top = Math.Clamp(Top, screen.Top / dpi.DpiScaleY,
            Math.Max(screen.Top / dpi.DpiScaleY, screen.Bottom / dpi.DpiScaleY - ActualHeight));
        SavePosition();
    }

    void SavePosition()
    {
        if (WindowState != WindowState.Normal || ActualWidth < MinWidth || ActualHeight < MinHeight)
        {
            Save();
            return;
        }
        Pref.Width = ActualWidth;
        Pref.Height = ActualHeight;
        Pref.X = Left;
        Pref.Y = Top;
        Save();
    }

    void TrayMenu()
    {
        if (tray == null) return;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T("Показать / скрыть", "Show / hide"), null, (_, _) => Toggle());
        menu.Items.Add(T("Обновить", "Refresh"), null, (_, _) => Refresh());
        menu.Items.Add(T("Настройки", "Settings"), null, (_, _) => { Reveal(); OpenSettings(); });
        menu.Items.Add(T("Выход", "Quit"), null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip?.Dispose();
        tray.ContextMenuStrip = menu;
    }

    public void Reveal()
    {
        Show();
        WindowState = WindowState.Normal;
        Pin();
        Activate();
        KeepOnScreen();
    }
    void Toggle()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) Reveal();
        else if (tray == null) Close();
        else { SavePosition(); Hide(); }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!exiting && tray != null && !shuttingDown)
        {
            e.Cancel = true;
            SavePosition();
            Hide();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        shuttingDown = true;
        shutdown.Cancel();
        monitorCts?.Cancel();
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
