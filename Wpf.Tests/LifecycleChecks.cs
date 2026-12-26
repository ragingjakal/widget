using System.Windows.Threading;
using System.Windows.Media.Imaging;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    async Task CheckImageCancellation()
    {
        active = "notes";
        ShowPage();
        var data = new MidwayData(store.Folder);
        var item = data.Catalog["items"].First(pair=>pair.Value.Asset.Length>0);
        string key = "items/"+item.Value.Asset;
        var pending = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        portraitCache[key] = pending.Task;
        var box = Art(data,new("items",item.Key));
        stage.Children.Add(box);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        await Task.Delay(260);
        Assert(pageImages != null && waitingForImage.Count==1,"one visible image request");
        var token = pageImages!.Token;
        current = box;
        Hide();
        Assert(token.IsCancellationRequested && !portraitCache.ContainsKey(key),"cancel unfinished image");
        var sample = BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{10,20,30,255},4);
        pending.SetResult(sample);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(box.Child is not Image && pageImages==null,"ignore late image while hidden");
        portraitCache[key] = Task.FromResult<BitmapSource?>(sample);
        Show();
        await Task.Delay(280);
        Assert(box.Child is Image image && image.Source==sample && waitingForImage.Count==0,"restore cached image");
        token = pageImages!.Token;
        ShowPage();
        Assert(token.IsCancellationRequested && pageImages==null,"cancel on tab change");
    }

    internal async Task CheckLifecycle()
    {
        Assert(VisualActive && !VisualToken.IsCancellationRequested,"visible session");
        Pref.Modules = ["timer","notes","reminders"];
        Pref.TimerSeconds = 1;
        active = "timer";
        RenderShell();
        ShowPage();
        snow.Enabled = true;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(snow.Running==SystemParameters.ClientAreaAnimation,"respect motion setting");
        clockAction!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(countdown.IsRunning && clockTimer.IsEnabled && deadlineTimer.IsEnabled,"start clock");
        var token = VisualToken;
        Hide();
        Assert(!VisualActive && token.IsCancellationRequested && presentation==PresentationState.TrayHidden,"hide cancels paint work");
        Assert(!snow.Running && !clockTimer.IsEnabled && deadlineTimer.IsEnabled && !refreshTimer.IsEnabled,"only functional timer");
        var previous=clockFace!.Text;
        await Task.Delay(1300);
        Assert(!countdown.IsRunning && !deadlineTimer.IsEnabled && clockFace.Text==previous,"hidden completion without paint");
        Show();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(!countdown.IsRunning && !clockTimer.IsEnabled && !deadlineTimer.IsEnabled,"no second completion");
        SelectTab("notes");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        int starts=0;
        resumeMonitor = _ => { starts++; return Task.CompletedTask; };
        for(int i=0;i<5;i++)
        {
            WindowState=WindowState.Minimized;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert(presentation==PresentationState.Minimized && !snow.Running && !clockTimer.IsEnabled,"minimized");
            WindowState=WindowState.Normal;
            Hide();
            Assert(!resumeTimer.IsEnabled && stage.Children.Count==1,"discard stale animation");
            Show();
            Assert(VisualActive && snow.Running==SystemParameters.ClientAreaAnimation,"visible again");
        }
        await Task.Delay(280);
        Assert(starts==1,"debounced monitor");
        SelectTab("timer");
        clockAction!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SelectTab("notes");
        Assert(!clockTimer.IsEnabled && deadlineTimer.IsEnabled,"inactive tab");
        SetSleeping(true);
        Assert(!snow.Running && !VisualActive && !clockTimer.IsEnabled,"suspend");
        Thread.Sleep(1120); // Simulate overdue Dispatcher work. This does not suspend Windows.
        SetSleeping(false);
        SetSleeping(false);
        Assert(!countdown.IsRunning && !deadlineTimer.IsEnabled && VisualActive,"wake once despite duplicate notification");
        long uptime=0;
        var simulated=new Counter(()=>uptime);
        simulated.Start();
        uptime += 3*TimeSpan.TicksPerSecond;
        simulated.Stop();
        uptime += TimeSpan.TicksPerDay;
        simulated.Start();
        uptime += TimeSpan.TicksPerSecond;
        Assert(simulated.Elapsed.TotalSeconds==4,"paused duration excluded");
        snow.Enabled = false;
        await CheckImageCancellation();
    }
}