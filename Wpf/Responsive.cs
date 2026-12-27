using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    // WPF already supplies device-independent dimensions. Never multiply page sizes by monitor DPI.
    readonly ScaleTransform pageScale = new(), chromeScale = new();
    readonly ScrollViewer tabStrip = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        PanningMode = PanningMode.HorizontalOnly, Focusable = false
    };
    readonly Grid tabBar = Columns(0,-1,0);
    Button? scrollLeft, scrollRight;
    const int TabPitch = 36;

    void BuildNavigation(Grid shell)
    {
        stage.LayoutTransform = pageScale;
        header.LayoutTransform = tabBar.LayoutTransform = chromeScale;
        shell.RowDefinitions[0].Height = GridLength.Auto;
        header.Height = 39;
        Grid.SetRow(tabBar,2);
        tabBar.Margin = new(0,6,0,0);
        tabStrip.Content = dock;
        tabStrip.PreviewMouseWheel += (_,e) =>
        {
            if (tabStrip.ScrollableWidth <= 0) return;
            tabStrip.ScrollToHorizontalOffset(tabStrip.HorizontalOffset - Math.Sign(e.Delta)*TabPitch*2);
            e.Handled = true;
        };
        tabStrip.ScrollChanged += (_,_) =>
        {
            dock.MinWidth = tabStrip.ViewportWidth;
            if (scrollLeft != null) scrollLeft.IsEnabled = tabStrip.HorizontalOffset > .5;
            if (scrollRight != null) scrollRight.IsEnabled = tabStrip.HorizontalOffset < tabStrip.ScrollableWidth-.5;
        };
        scrollLeft = Tool("\uE76B",T("Вкладки левее","Scroll left"),() => tabStrip.PageLeft());
        scrollRight = Tool("\uE76C",T("Вкладки правее","Scroll right"),() => tabStrip.PageRight());
        Add(tabBar,scrollLeft,0);
        Add(tabBar,tabStrip,1);
        Add(tabBar,scrollRight,2);
        shell.Children.Add(tabBar);
    }

    bool FitNavigation()
    {
        double w = Math.Max(0,ActualWidth-36), h = Math.Max(0,ActualHeight-105);
        // LayoutTransform measures vector content at the new size. Snap the base
        // text em to device pixels, then return to DIPs before WPF renders glyphs.
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        double EmScale(double scale,double em) =>
            Math.Clamp(Math.Round(em*scale*dpi)/(em*dpi),1,1.85);
        double content = EmScale(Math.Clamp(Math.Min(w/342,h/212),1,1.85),12);
        double chrome = EmScale(1 + .42*(content-1),16);
        snow.PanelDepth = tabBar.ActualHeight > 0 ? tabBar.ActualHeight*chrome+8 : snow.PanelDepth;
        pageScale.ScaleX = pageScale.ScaleY = content;
        chromeScale.ScaleX = chromeScale.ScaleY = chrome;
        double slot = (ActualWidth-20)/chrome/Math.Max(1,tabs.Count);
        if (scrollLeft != null && scrollRight != null)
            scrollLeft.Visibility = scrollRight.Visibility = slot < TabPitch ? Visibility.Visible : Visibility.Collapsed;
        return slot >= 127;
    }

    void ToggleMaximized()
    {
        if (viewOnly || shuttingDown) return;
        if (WindowState == WindowState.Normal) SavePosition();
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        if (WindowState == WindowState.Normal) Dispatcher.InvokeAsync(KeepOnScreen);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SizeLimits
    {
        public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack;
    }

    nint BoundsMessage(nint hwnd, int message, nint wp, nint lp, ref bool handled)
    {
        if (message == 0x24 && lp != 0) // WM_GETMINMAXINFO in physical monitor coordinates
        {
            var screen = Forms.Screen.FromHandle(hwnd);
            var area = screen.WorkingArea;
            var bounds = Marshal.PtrToStructure<SizeLimits>(lp);
            bounds.MaxPosition = new(area.Left-screen.Bounds.Left,area.Top-screen.Bounds.Top);
            bounds.MaxSize = new(area.Width,area.Height);
            var dpi = VisualTreeHelper.GetDpi(this);
            bounds.MinTrack = new((int)Math.Ceiling(MinWidth*dpi.DpiScaleX),(int)Math.Ceiling(MinHeight*dpi.DpiScaleY));
            Marshal.StructureToPtr(bounds,lp,false);
            handled = true;
        }
        return 0;
    }
}