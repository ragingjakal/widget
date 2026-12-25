using System.IO;
using System.Media;
using System.Windows.Automation;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    // Два коротких импульса с плавным затуханием. Амплитуда меняется только в нашем буфере PCM.
    static byte[] AlarmWave(int volume)
    {
        const int rate = 24000, samples = rate * 6 / 5;
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        w.Write("RIFF"u8); w.Write(36+samples*2); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate);
        w.Write(rate*2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples*2);
        double Pulse(double t) => t < 0 ? 0 : (1-Math.Exp(-300*t))*Math.Exp(-7*t) *
            (Math.Sin(Math.Tau*(840*t + 11*(1-Math.Exp(-9*t)))) + .2*Math.Sin(Math.Tau*1735*t));
        for (int i=0;i<samples;i++)
        {
            double t = (double)i/rate;
            w.Write((short)(21000 * (volume/100d) * (Pulse(t)+Pulse(t-.34))));
        }
        return buffer.ToArray();
    }

    int playing;
    void PlayAlarm(int volume)
    {
        if (volume <= 0 || Interlocked.Exchange(ref playing,1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                using var sound = new SoundPlayer(new MemoryStream(AlarmWave(volume)));
                sound.PlaySync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { }
            finally { Interlocked.Exchange(ref playing,0); }
        });
    }

    FrameworkElement AlarmOptions(Preferences draft)
    {
        var list = new StackPanel();
        var sound = Check(T("Звук окончания","Completion sound"),draft.AlarmEnabled);
        sound.Click += (_,_) => draft.AlarmEnabled = sound.IsChecked == true;
        list.Children.Add(sound);
        var row = Columns(-1,43,32);
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = draft.AlarmVolume,
            VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true, SmallChange = 1 };
        AutomationProperties.SetName(slider,T("Громкость таймера","Timer volume"));
        var label = Text($"{draft.AlarmVolume}%",11,"Muted");
        label.HorizontalAlignment = HorizontalAlignment.Center;
        slider.ValueChanged += (_,_) =>
        {
            draft.AlarmVolume = (int)Math.Round(slider.Value);
            label.Text = $"{draft.AlarmVolume}%";
        };
        Add(row,slider,0);
        Add(row,label,1);
        Add(row,Tool("\uE768",T("Прослушать","Preview sound"),()=>PlayAlarm(draft.AlarmVolume)),2);
        list.Children.Add(row);
        return list;
    }
}
