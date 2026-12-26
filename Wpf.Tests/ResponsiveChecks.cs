using System.Windows.Interop;
using System.Windows.Threading;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task CheckResponsive()
    {
        Pref.Modules = [..Preferences.Tabs, "extra0", "extra1","extra2","extra3"];
        Pref.Lat = 55;
        Pref.Lon = 37;
        cache.Weather = new(DateTimeOffset.Now,new("Санкт-Петербург · Saint Petersburg",2,-12,-16,4,70,754,
            Enumerable.Range(1,3).Select(i => new Day(new DateOnly(2026,1,i),71,-12,-17)).ToArray()));
        Pref.Currencies = [..Preferences.Defaults];
        async Task Layout()
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            UpdateLayout();
        }
        foreach (var (w,h) in new[] {(280,260),(354,344),(640,520),(1060,640),(890,260),(280,650)})
        {
            Width=w;
            Height=h;
            Pref.Lang = w%3 == 0 ? "en" : "ru";
            RenderShell();
            await Layout();
            Assert(tabs.Count==Pref.Modules.Length && tabs.Values.All(b=>b.ActualWidth>=33),"minimum tab targets");
            if (w==280)
            {
                Assert(tabStrip.ScrollableWidth > 200 && scrollRight!.IsVisible,"narrow overflow");
                tabs["extra3"].BringIntoView();
                await Layout();
                Assert(tabStrip.HorizontalOffset>0,"last tab reachable");
            }
            foreach (var key in new[] {"weather","currency","crypto","timer","tasks","notes","clipboard","reminders"})
            {
                active = key;
                ShowPage();
                await Layout();
                Assert(current!.ActualWidth>=200 && current.ActualHeight>=126,key+" page bounds");
                Assert(stage.Children.Count==1 && stage.ActualWidth*pageScale.ScaleX<=panel.ActualWidth+2,"fit "+key);
                Assert(pageScale.ScaleX is >=1 and <=1.85,"bounded type scale");
                if(key=="weather")
                {
                    var temp=All<TextBlock>(current!).First(t=>t.Text=="-12°");
                    if(w>1000) Assert(temp.FontSize*pageScale.ScaleY>80,"large weather");
                }
                if(key=="currency")
                {
                    Assert(All<Button>(current!).Count()==5,"five currency controls");
                    Assert(All<Button>(current!).All(b=>b.ActualHeight>=31),"usable quote rows");
                }
            }
        }
        Width=354;
        Height=344;
        await Layout();
        var hwnd = new WindowInteropHelper(this).Handle;
        Assert(GetWindowRect(hwnd,out var before),"original bounds");
        var area = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
        ToggleMaximized();
        await Layout();
        Assert(WindowState==WindowState.Maximized && GetWindowRect(hwnd,out var max) &&
            max.Left==area.Left && max.Top==area.Top && max.Right==area.Right && max.Bottom==area.Bottom,"maximize to work area");
        ToggleMaximized();
        await Layout();
        Assert(WindowState==WindowState.Normal && GetWindowRect(hwnd,out var after) && before.Equals(after),"restore bounds");
        var negative = new WindowRect { Left=-2440, Top=-300, Right=-1440, Bottom=360 };
        Fit(ref negative,new System.Drawing.Rectangle(-1920,-120,1920,1040),0);
        Assert(negative.Left==-1920 && negative.Top==-120 && negative.Right==-920,"negative monitor coordinates");
        Console.WriteLine($"Responsive checks at Windows DPI scale {VisualTreeHelper.GetDpi(this).DpiScaleX}");
    }
}