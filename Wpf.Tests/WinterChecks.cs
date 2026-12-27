using static DesktopWidget.Checks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task TestWinter()
    {
        var original=Pref.Theme;
        var ink=(SolidColorBrush)B("Ink");
        OpenSettings();
        await Task.Delay(350);
        preview!.Theme="light";
        Theme();
        holidaySwitch!.IsChecked=true;
        Assert(!Pref.Snow && Pref.Theme==original && ink.Color==Tint(Palettes["light"][5]),"draft brushes");
        Assert(snow.Running==SystemParameters.ClientAreaAnimation,"live effects");
        Hide();
        Assert(!snow.Running,"hidden");
        Show();
        WindowState=WindowState.Minimized;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(!snow.Running,"minimized");
        WindowState=WindowState.Normal;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(snow.Running==SystemParameters.ClientAreaAnimation,"restore");
        CloseSettings();
        Assert(!snow.Running && ink.Color==Tint(Palettes[original][5]),"cancel");
        Pref.Snow=Pref.Blizzard=true;
        Theme();
        // Advance only the test clock. Production uses the same natural rate in both modes.
        var settle = typeof(SnowLayer).GetMethod("Settle",System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.CreateDelegate<Action<double>>(snow);
        var origin = snow.Snapshot();
        var heights = (double[])typeof(SnowLayer).GetField("heights",System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.GetValue(snow)!;
        snow.Blizzard=false;
        for(int level=0;level<2;level++)
        {
            snow.Level=level;
            for(int i=0;i<2000;i++) settle(.04);
            Assert(level==0 ? heights.Min()>=9.5 && heights.Max()<=14.5 :
                heights.Min()>20 && heights.Max()<snow.PanelDepth,"snow cap "+level);
            origin();
        }
        snow.Level=2;
        for(int i=0;i<200;i++) settle(.04);
        var reference=heights.ToArray();
        for(int i=0;i<2000;i++) settle(.04);
        Assert(heights.Max()<=snow.PanelDepth+10 && heights.Max()>snow.PanelDepth,"normal cap");
        origin();
        snow.Blizzard=true;
        for(int i=0;i<200;i++) settle(.04);
        Assert(reference.SequenceEqual(heights),"identical accumulation");
        for(int i=0;i<30000;i++) settle(.04);
        Assert(heights.All(h=>h==snow.ActualHeight) && snow.Covered(new Point(120,1)),"full and bounded");
        snow.Sweep(new Point(120,150));
        for(int i=0;i<12;i++) settle(.04);
        Assert(!snow.Covered(new Point(120,150)) && snow.Covered(new Point(60,150)),"local clearing");
        StopHoliday();
        Assert(!snow.Running && !Pref.Snow && !Pref.Blizzard,"emergency");
        active="calculator";
        Pref.Modules=[active];
        RenderShell();
        ShowPage();
        foreach(var size in new[]{(280,260),(670,540),(980,780)})
        {
            Width=size.Item1;
            Height=size.Item2;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert(All<TextBlock>(current!).All(t=>t.Effect==null && t.CacheMode==null),"vector text");
            Assert(All<Button>(current!).All(b=>b.ActualWidth>0 && b.ActualHeight>0),"buttons");
            foreach(double dpi in new[]{96d,120d,144d})
            {
                var image=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth*dpi/96),
                    (int)Math.Ceiling(ActualHeight*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
                image.Render((Visual)Content);
                var pixels=new int[image.PixelWidth*image.PixelHeight];
                image.CopyPixels(pixels,image.PixelWidth*4,0);
                Assert(pixels.Distinct().Take(100).Count()==100,"DPI render "+dpi);
            }
        }
        ToggleMaximized();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(WindowState==WindowState.Maximized && pageScale.ScaleX>1,"maximize");
        ToggleMaximized();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(WindowState==WindowState.Normal,"restore");
    }
}
