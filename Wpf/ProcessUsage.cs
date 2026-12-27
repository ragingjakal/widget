using System.Diagnostics;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    readonly DispatcherTimer usageTimer=new(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(1.5) };
    TextBlock? usageLabel;
    (long Stamp, TimeSpan Cpu)? previousUsage;
    string cpuValue="N/A", ramValue="N/A";

    void SetupUsageMeter()
    {
        usageTimer.Tick+=(_,_)=>SampleUsage();
        header.SizeChanged+=(_,_)=>DrawUsage();
    }

    void SyncUsageMeter()
    {
        if(!VisualActive || !Pref.ShowProcessUsage || usageLabel==null)
        {
            usageTimer.Stop();
            previousUsage=null;
            cpuValue=ramValue="N/A";
            DrawUsage();
        }
        else if(!usageTimer.IsEnabled)
        {
            SampleUsage();
            usageTimer.Start();
        }
    }

    void SampleUsage()
    {
        if(!VisualActive || !Pref.ShowProcessUsage) return;
        try
        {
            using var self=Process.GetCurrentProcess();
            var cpu=self.TotalProcessorTime;
            long now=Stopwatch.GetTimestamp();
            if(previousUsage is { } last && now>last.Stamp && cpu>=last.Cpu)
            {
                double percent=100*(cpu-last.Cpu).TotalSeconds /
                    (Stopwatch.GetElapsedTime(last.Stamp,now).TotalSeconds*Environment.ProcessorCount);
                cpuValue=$"{Math.Clamp(percent,0,100):0.#}%";
            }
            previousUsage=(now,cpu);
            double mib=Environment.WorkingSet/1048576d;
            ramValue=mib>=1024 ? $"{mib/1024:0.#} GB" : $"{mib:0} MB";
        }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            previousUsage=null;
            cpuValue=ramValue="N/A";
        }
        DrawUsage();
    }

    void DrawUsage()
    {
        if(usageLabel==null) return;
        bool narrow=header.ActualWidth<380;
        usageLabel.FontSize=header.ActualWidth<290 ? 9.5 : narrow ? 10.5 : 11.5;
        usageLabel.Text="CPU "+cpuValue+(narrow?"\n":"    ")+"RAM "+ramValue;
    }
}
