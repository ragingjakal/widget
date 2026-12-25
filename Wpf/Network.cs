using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    sealed record Reading(string Id, IPAddress? Gateway, long Received, long Sent, long Stamp);

    static Reading? ReadNetwork()
    {
        Reading? fallback = null;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var gateway = adapter.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any));
                var counters = adapter.GetIPStatistics();
                var sample = new Reading(adapter.Id, gateway, counters.BytesReceived, counters.BytesSent, Stopwatch.GetTimestamp());
                if (gateway != null) return sample;
                fallback ??= sample;
            }
            catch (NetworkInformationException) { }
        }
        return fallback;
    }

    string Rate(double bytes) => bytes >= 1048576
        ? $"{bytes/1048576:F1} " + T("МБ/с","MiB/s")
        : $"{bytes/1024:F1} " + T("КБ/с","KiB/s");

    FrameworkElement NetworkView()
    {
        var list = new StackPanel();
        var cards = Columns(-1,-1);
        TextBlock Meter(string name, int col)
        {
            var stack = new StackPanel();
            stack.Children.Add(Text(name,11,"Muted"));
            var number = Text("—",15,bold:true);
            stack.Children.Add(number);
            var card = Card(stack);
            card.Margin = new(2);
            Add(cards,card,col);
            return number;
        }
        var down = Meter(T("↓ Приём","↓ Download"),0);
        var up = Meter(T("↑ Отдача","↑ Upload"),1);
        list.Children.Add(cards);
        TextBlock Row(string label)
        {
            var row = Columns(-1,0);
            row.Margin = new(6,4,6,2);
            Add(row,Text(label,11.5,"Muted"),0);
            var value = Text("—",12,bold:true);
            Add(row,value,1);
            list.Children.Add(row);
            return value;
        }
        var latency = Row(T("Пинг до шлюза","Gateway latency"));
        var loss = Row(T("Без ответа","Unanswered"));
        var info = Text("",10.5,"Muted");
        info.Margin = new(6,4,6,3);
        info.TextWrapping = TextWrapping.Wrap;
        list.Children.Add(info);
        var details = new StackPanel { Visibility = Visibility.Collapsed };
        var peaks = Text("",11);
        var totals = Text("",11);
        details.Children.Add(peaks);
        details.Children.Add(totals);
        var toggle = ActionButton(T("Подробности","Details"),() =>
            details.Visibility = details.IsVisible ? Visibility.Collapsed : Visibility.Visible);
        toggle.Background = B("Field");
        list.Children.Add(toggle);
        list.Children.Add(details);

        async Task Run(CancellationToken token)
        {
            Reading? previous = null;
            var samples = new Queue<bool>();
            double peakDown = 0, peakUp = 0, received = 0, sent = 0;
            bool probe = Pref.ProbeGateway;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    Reading? now;
                    try { now = await Task.Run(ReadNetwork,token); }
                    catch (NetworkInformationException) { now = null; }
                    token.ThrowIfCancellationRequested();
                    if (now == null || previous == null || now.Id != previous.Id || !Equals(now.Gateway,previous.Gateway))
                    {
                        samples.Clear();
                        peakDown = peakUp = received = sent = 0;
                        down.Text = up.Text = latency.Text = loss.Text = "—";
                        peaks.Text = totals.Text = "";
                    }
                    else
                    {
                        double seconds = Math.Max(.001,Stopwatch.GetElapsedTime(previous.Stamp,now.Stamp).TotalSeconds);
                        long rx = Math.Max(0,now.Received - previous.Received), tx = Math.Max(0,now.Sent - previous.Sent);
                        received += rx;
                        sent += tx;
                        down.Text = Rate(rx/seconds);
                        up.Text = Rate(tx/seconds);
                        peakDown = Math.Max(peakDown,rx/seconds);
                        peakUp = Math.Max(peakUp,tx/seconds);
                        peaks.Text = T("Пик","Peak") + $"  ↓ {Rate(peakDown)}   ↑ {Rate(peakUp)}";
                        totals.Text = T("За сеанс","Session") + $"  ↓ {received/1048576:F1}   ↑ {sent/1048576:F1} " + T("МБ","MiB");
                    }
                    previous = now;
                    info.Text = now == null ? T("Нет подключения","Disconnected") :
                        !probe ? T("Пинг выключен в настройках","Ping disabled in settings") :
                        now.Gateway == null ? T("Нет шлюза IPv4","No IPv4 gateway") :
                        T("Последние 30 запросов к шлюзу","Last 30 gateway requests");
                    var interval = Task.Delay(2000,token);
                    if (probe && now?.Gateway is IPAddress address)
                    {
                        PingReply? reply = null;
                        try
                        {
                            using var ping = new Ping();
                            reply = await ping.SendPingAsync(address,900);
                        }
                        catch (PingException) { }
                        token.ThrowIfCancellationRequested();
                        bool ok = reply?.Status == IPStatus.Success;
                        samples.Enqueue(ok);
                        if (samples.Count > 30) samples.Dequeue();
                        int missed = samples.Count(v => !v);
                        latency.Text = ok ? $"{reply!.RoundtripTime} " + T("мс","ms") : "—";
                        loss.Text = $"{missed}/{samples.Count}  ·  {100d*missed/samples.Count:F0}%";
                        if (missed == samples.Count) info.Text = T("Шлюз может блокировать ICMP","Gateway may block ICMP");
                    }
                    await interval;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                info.Text = T("Данные сети недоступны","Network unavailable");
            }
        }
        monitorCts = new();
        if (IsVisible) _ = Run(monitorCts.Token);
        return Scroll(list);
    }
}
