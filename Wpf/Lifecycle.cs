using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    enum PresentationState { Starting, Visible, Minimized, TrayHidden, Suspended, Closed }

    PresentationState presentation;
    bool sleeping, repaintOnReturn;
    long lastVisualFetch;
    CancellationTokenSource? visualWork;
    bool VisualActive => presentation == PresentationState.Visible;
    CancellationToken VisualToken => visualWork?.Token ?? new CancellationToken(true);
    Func<CancellationToken,Task>? resumeMonitor;
    readonly DispatcherTimer resumeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };

    void SetupLifecycle()
    {
        IsVisibleChanged += (_,_) => SyncPresentation();
        StateChanged += (_,_) => SyncPresentation();
        resumeTimer.Tick += (_,_) =>
        {
            resumeTimer.Stop();
            if (!VisualActive) return;
            StartMonitor();
            foreach (var load in waitingForImage.ToArray()) load();
            if (!offline && Environment.TickCount64-lastVisualFetch >= refreshTimer.Interval.TotalMilliseconds)
                Refresh();
        };
    }

    void StartMonitor()
    {
        if (!VisualActive || resumeMonitor == null || monitorCts != null) return;
        monitorCts = new();
        _ = resumeMonitor(monitorCts.Token);
    }

    void StopMonitor()
    {
        monitorCts?.Cancel();
        monitorCts?.Dispose();
        monitorCts = null;
    }

    void SetSleeping(bool suspended)
    {
        sleeping = suspended;
        SyncPresentation();
        // A resume notification can arrive even if the suspend notification was missed.
        if (!suspended && !shuttingDown)
        {
            Tick();
            UpdateClockSchedule();
            CheckReminders();
        }
    }

    void SyncPresentation()
    {
        var next = shuttingDown ? PresentationState.Closed :
            sleeping ? PresentationState.Suspended :
            !IsLoaded ? PresentationState.Starting :
            !IsVisible ? PresentationState.TrayHidden :
            WindowState == WindowState.Minimized ? PresentationState.Minimized : PresentationState.Visible;
        if (next == presentation) return;
        bool first = presentation == PresentationState.Starting;
        presentation = next;
        Listen();
        snow.Paused = !VisualActive;
        SyncHorrorEffects();
        if (!VisualActive)
        {
            StopMonitor();
            resumeTimer.Stop();
            refreshTimer.Stop();
            CancelImages(leavingPage:false);
            visualWork?.Cancel();
            visualWork?.Dispose();
            visualWork = null;
            // Do not wait for a rendering callback while the window has no presentation surface.
            for (int i=stage.Children.Count-1;i>=0;i--)
                if (stage.Children[i] != current) stage.Children.RemoveAt(i);
            if (current != null)
            {
                current.BeginAnimation(OpacityProperty,null);
                current.RenderTransform = Transform.Identity;
            }
        }
        else
        {
            visualWork = new();
            if (!offline) refreshTimer.Start();
            if (!first)
            {
                if (repaintOnReturn)
                {
                    repaintOnReturn = false;
                    if (settings) refreshCatalog?.Invoke();
                    else if (active is "currency" or "weather" or "crypto") ShowPage();
                }
                refreshReminders?.Invoke();
                UpdateStatus();
                Tick();
                resumeTimer.Start();
            }
        }
        UpdateClockSchedule();
    }
}