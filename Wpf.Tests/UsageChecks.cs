using static DesktopWidget.Checks;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task TestUsage()
    {
        Assert(VisualActive && usageTimer.IsEnabled && previousUsage!=null,"baseline");
        await Task.Delay(1800);
        Assert(cpuValue.Contains('%') && ramValue.EndsWith("B"),"real process values");
        foreach(int width in new[]{280,354,640,1100})
        {
            Width=width;
            await Task.Delay(100);
            UpdateLayout();
            var label=usageLabel!;
            var center=label.TranslatePoint(new Point(label.ActualWidth/2,0),header).X;
            Assert(Math.Abs(center-header.ActualWidth/2)<1.5,"center "+width);
            var buttons=(StackPanel)header.Children[1];
            Assert(buttons.TranslatePoint(new Point(buttons.ActualWidth,0),header).X<=header.ActualWidth+1 &&
                buttons.TranslatePoint(new Point(),header).X>=center+label.ActualWidth/2-1,"tools fit "+width);
        }
        Hide();
        await Task.Delay(1650);
        Assert(!usageTimer.IsEnabled && previousUsage==null && cpuValue=="N/A","hidden");
        Show();
        await Task.Delay(120);
        Assert(usageTimer.IsEnabled && previousUsage!=null && cpuValue=="N/A","new baseline");
        WindowState=WindowState.Minimized;
        Assert(!usageTimer.IsEnabled && previousUsage==null,"minimized");
        WindowState=WindowState.Normal;
        OpenSettings();
        await Task.Delay(360);
        All<CheckBox>(current!).Single(b=>b.Content as string=="CPU и RAM виджета").IsChecked=false;
        All<Button>(current!).First(b=>b.Content as string=="Сохранить").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(330);
        Assert(!usageTimer.IsEnabled && usageLabel==null && !store.Load().Settings.ShowProcessUsage,"disabled and saved");
    }
}
