using System.IO;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    static readonly string[] HorrorMessages = ["Смерть", "Убийство", "666", "Безумие", "Я здесь", "Не оборачивайся"];
    readonly Canvas horrorFrame = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly TextBlock horrorMessage = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.SemiBold, IsHitTestVisible = false, FontSize = 12
    };
    readonly List<(Path Shape, int Side, double Position)> horrorDrops = new();
    readonly Dictionary<Path,long> wipedDrops = new();
    readonly DispatcherTimer horrorTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    readonly MediaPlayer horrorPlayer = new();
    bool horror, horrorMuted;
    double horrorVolume = 0.06;
    long nextHorrorMessage, hideHorrorMessage;
    int previousScream = -1;
    string? horrorAudioFolder;

    void AddHorrorEffects(Grid shell)
    {
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var caption = new Border
        {
            Height = 20, Child = horrorMessage, BorderThickness = new Thickness(0,1,0,0),
            BorderBrush = B("Line"), Visibility = Visibility.Collapsed
        };
        horrorMessage.Foreground = B("Ink");
        Grid.SetRow(caption,3);
        shell.Children.Add(caption);
        Grid.SetRowSpan(horrorFrame,4);
        horrorFrame.Margin = new Thickness(-9,-6,-9,-8);
        shell.Children.Add(horrorFrame);
        horrorFrame.SizeChanged += (_,_) => ArrangeHorrorDrops();
        for (int i=0; i<24; i++)
        {
            var drop = new Path
            {
                Width = Random.Shared.Next(3,8), Height = Random.Shared.Next(10,38),
                Fill = new SolidColorBrush(Tint(i%3==0 ? "#D32B42" : "#8D112C")),
                Stretch = Stretch.Fill,
                Data = Geometry.Parse("M0,0 C2,3 5,0 6,5 C5,12 6,18 4,25 C2,29 1,25 2,19 C3,12 0,7 0,0 Z")
            };
            horrorFrame.Children.Add(drop);
            horrorDrops.Add((drop,i%2,(i/2+0.2+Random.Shared.NextDouble()*0.5)/12));
        }
        horrorFrame.Visibility = Visibility.Collapsed;
        horrorTimer.Tick += (_,_) => TickHorror();
        PreviewMouseMove += (_,e) =>
        {
            if (!horrorTimer.IsEnabled || viewOnly) return;
            var point = e.GetPosition(horrorFrame);
            foreach (var (drop,_,_) in horrorDrops)
            {
                var bounds = new Rect(Canvas.GetLeft(drop)-5,Canvas.GetTop(drop)-4,drop.Width+10,drop.Height+8);
                if (drop.Opacity > 0 && bounds.Contains(point))
                {
                    drop.Opacity = 0;
                    wipedDrops[drop] = Environment.TickCount64 + Random.Shared.Next(8000,12001);
                }
            }
        };
        AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((_,_) => PlayHorrorSound()),true);
        horrorMessage.IsVisibleChanged += (_,_) => { if (!caption.IsVisible) horrorMessage.Text = ""; };
    }

    void ArrangeHorrorDrops()
    {
        foreach (var (drop,side,position) in horrorDrops)
        {
            Canvas.SetLeft(drop,side == 0 ? 1 : Math.Max(0,horrorFrame.ActualWidth-drop.Width-1));
            Canvas.SetTop(drop,position*Math.Max(0,horrorFrame.ActualHeight-drop.Height));
        }
    }

    void SetHorror(bool enabled)
    {
        horror = enabled;
        ((Border)horrorMessage.Parent).Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Theme();
        SyncHorrorEffects();
    }

    void SyncHorrorEffects()
    {
        bool running = horror && VisualActive;
        horrorFrame.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (running)
        {
            if (!horrorTimer.IsEnabled)
            {
                nextHorrorMessage = NextHorrorMessage(Environment.TickCount64);
                horrorTimer.Start();
            }
            return;
        }

        horrorTimer.Stop();
        horrorMessage.Text = "";
        hideHorrorMessage = 0;
        foreach (var drop in wipedDrops.Keys) drop.Opacity = 1;
        wipedDrops.Clear();
        horrorPlayer.Close();
        if ((!horror || shuttingDown) && horrorAudioFolder is string folder)
        {
            horrorAudioFolder = null;
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try { Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static long NextHorrorMessage(long now) => now + Random.Shared.Next(30000,120001);

    void TickHorror()
    {
        long now = Environment.TickCount64;
        foreach (var pair in wipedDrops.ToArray())
        {
            if (pair.Value > now) continue;
            pair.Key.Opacity = 1;
            wipedDrops.Remove(pair.Key);
        }
        if (hideHorrorMessage != 0 && now >= hideHorrorMessage)
        {
            horrorMessage.Text = "";
            hideHorrorMessage = 0;
        }
        if (now < nextHorrorMessage) return;
        horrorMessage.Text = HorrorMessages[Random.Shared.Next(HorrorMessages.Length)];
        hideHorrorMessage = now+3000;
        nextHorrorMessage = NextHorrorMessage(now);
    }

    Panel HorrorControls()
    {
        var controls = new StackPanel
        {
            Margin = new Thickness(0,12,0,6),
            Visibility = horror ? Visibility.Visible : Visibility.Collapsed
        };
        var label = T("Громкость Horror","Horror volume");
        controls.Children.Add(Text(label));
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = horrorVolume };
        System.Windows.Automation.AutomationProperties.SetName(volume,label);
        volume.ValueChanged += (_,_) => horrorPlayer.Volume = horrorVolume = volume.Value;
        controls.Children.Add(volume);
        var mute = Check(T("Отключить звук Horror","Mute Horror"),horrorMuted);
        mute.Click += (_,_) =>
        {
            horrorMuted = mute.IsChecked == true;
            if (horrorMuted) horrorPlayer.Close();
        };
        controls.Children.Add(mute);
        controls.Children.Add(ActionButton(T("Отключить Horror","Turn off Horror"),() =>
        {
            SetHorror(false);
            controls.Visibility = Visibility.Collapsed;
        }));
        return controls;
    }

    void PlayHorrorSound()
    {
        if (!horrorTimer.IsEnabled || horrorMuted || horrorVolume == 0) return;
        int choice = Random.Shared.Next(previousScream < 0 ? 10 : 9);
        if (previousScream >= 0 && choice >= previousScream) choice++;
        try
        {
            horrorAudioFolder ??= Directory.CreateTempSubdirectory("widget-horror-").FullName;
            string file = System.IO.Path.Combine(horrorAudioFolder,$"{choice}.wav");
            if (!File.Exists(file))
            {
                using var sound = typeof(MainWindow).Assembly.GetManifestResourceStream($"HorrorAudio.{choice}.wav");
                if (sound is null) return;
                using var output = File.Create(file);
                sound.CopyTo(output);
            }
            horrorPlayer.Close();
            horrorPlayer.Open(new Uri(file));
            horrorPlayer.Volume = horrorVolume;
            horrorPlayer.Play();
            previousScream = choice;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
