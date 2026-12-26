using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Input;
using Side = System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    // Interrupt time includes standby and hibernation but never follows manual wall-clock changes.
    // The stopwatch retains Stopwatch's original high-resolution source.
    [DllImport("kernel32.dll")]
    static extern ulong GetTickCount64();

    static long Uptime() => (long)GetTickCount64()*TimeSpan.TicksPerMillisecond;

    sealed class Counter(Func<long> now)
    {
        long accumulated, started;
        public bool IsRunning { get; private set; }
        public long ElapsedTicks => accumulated + (IsRunning ? Math.Max(0,now()-started) : 0);
        public TimeSpan Elapsed => TimeSpan.FromTicks(ElapsedTicks);
        public long ElapsedMilliseconds => ElapsedTicks/TimeSpan.TicksPerMillisecond;
        public void Start() { if (!IsRunning) { started=now(); IsRunning=true; } }
        public void Stop() { accumulated=ElapsedTicks; IsRunning=false; }
        public void Reset() { accumulated=0; IsRunning=false; }
    }

    readonly Counter countdown = new(Uptime), stopwatch = new(() => Stopwatch.GetElapsedTime(0).Ticks);
    readonly DispatcherTimer deadlineTimer = new();
    bool watchMode;
    TextBlock? clockFace;
    Button? clockAction;
    TextBox[]? timerInputs;
    string lastFace = "";

    void UpdateClockSchedule()
    {
        deadlineTimer.Stop();
        if (countdown.IsRunning && !shuttingDown)
        {
            var remaining = TimeSpan.FromSeconds(Pref.TimerSeconds)-countdown.Elapsed;
            deadlineTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1,Math.Ceiling(remaining.TotalMilliseconds)));
            deadlineTimer.Start();
        }
        if (VisualActive && clockFace != null && (watchMode ? stopwatch : countdown).IsRunning)
        {
            clockTimer.Interval = TimeSpan.FromMilliseconds(watchMode ? 100 : 200);
            clockTimer.Start();
        }
        else clockTimer.Stop();
    }

    void CheckDeadline()
    {
        deadlineTimer.Stop();
        Tick();
        if (countdown.IsRunning) UpdateClockSchedule();
    }

    void Tick()
    {
        if (countdown.IsRunning && countdown.Elapsed.TotalSeconds >= Pref.TimerSeconds)
        {
            countdown.Reset();
            if (!offline)
            {
                if (Pref.AlarmEnabled) PlayAlarm(Pref.AlarmVolume);
                Reveal();
                tray?.ShowBalloonTip(4000, NameOf("timer"), T("Время вышло","Time is up"),
                    System.Windows.Forms.ToolTipIcon.Info);
            }
            UpdateClockSchedule();
        }
        if (!VisualActive || clockFace == null || clockAction == null) return;
        var clock = watchMode ? stopwatch : countdown;
        string time;
        if (watchMode)
        {
            var elapsed = stopwatch.Elapsed;
            time = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}.{elapsed.Milliseconds/100}";
        }
        else
        {
            int remaining = Math.Max(0, Pref.TimerSeconds - (int)countdown.Elapsed.TotalSeconds);
            time = $"{remaining / 3600:00}:{remaining / 60 % 60:00}:{remaining % 60:00}";
        }
        if (lastFace != time) clockFace.Text = lastFace = time;
        string action = clock.IsRunning ? T("Пауза","Pause") : clock.ElapsedTicks > 0 ?
            T("Продолжить","Resume") : T("Старт","Start");
        if (clockAction.Content as string != action) clockAction.Content = action;
        if (timerInputs != null)
            foreach (var input in timerInputs)
                if (input.IsReadOnly != countdown.IsRunning) input.IsReadOnly = countdown.IsRunning;
    }

    static bool ValidPart(string text, int index) => text.Length <= 2 && text.All(char.IsAsciiDigit) &&
        (text.Length == 0 || int.Parse(text) <= (index == 0 ? 99 : 59));

    bool CommitDuration()
    {
        if (timerInputs == null || countdown.IsRunning) return true;
        int total = 0;
        for (int i = 0; i < 3; i++)
        {
            var input = timerInputs[i];
            if (!ValidPart(input.Text, i)) return false;
            int value = input.Text == "" ? 0 : int.Parse(input.Text);
            input.Text = value.ToString("00");
            total = total * 60 + value;
        }
        foreach (var field in timerInputs) field.BorderBrush = B(total > 0 ? "Line" : "Warning");
        if (total == 0) return false;
        if (Pref.TimerSeconds != total)
        {
            countdown.Reset();
            Pref.TimerSeconds = total;
            Save();
            Tick();
        }
        return true;
    }

    FrameworkElement TimerView()
    {
        var root = new DockPanel();
        var mode = Columns(-1,-1);
        for (int i = 0; i < 2; i++)
        {
            bool watch = i == 1;
            var b = ActionButton(watch ? T("Секундомер","Stopwatch") : T("Обратный отсчёт","Countdown"), () =>
            {
                if (watch == watchMode) return;
                CommitDuration();
                watchMode = watch;
                ShowPage(watch ? 1 : -1);
            });
            b.FontSize = 11.5;
            b.Padding = new(1,2,1,2);
            b.Background = watch == watchMode ? B("Hover") : Brushes.Transparent;
            Add(mode,b,i);
        }
        Dock(root, Card(mode, "Back",2), Side.Top);
        var actions = Columns(-1.35,-1);
        actions.Margin = new(0,5,0,2);
        var clock = watchMode ? stopwatch : countdown;
        clockAction = ActionButton("", () =>
        {
            if (clock.IsRunning) clock.Stop();
            else
            {
                if (!watchMode && !CommitDuration()) return;
                clock.Start();
            }
            Tick();
            UpdateClockSchedule();
        }, primary:true);
        clockAction.Height = 30;
        Add(actions,clockAction,0);
        var reset = ActionButton(T("Сброс","Reset"), () =>
        {
            clock.Reset();
            if (!watchMode && timerInputs != null)
            {
                int t = Pref.TimerSeconds;
                var values = new[] { t / 3600, t / 60 % 60, t % 60 };
                for (int i = 0; i < 3; i++)
                {
                    timerInputs[i].Text = values[i].ToString("00");
                    timerInputs[i].BorderBrush = B("Line");
                }
            }
            Tick();
            UpdateClockSchedule();
        });
        reset.Background = B("Field");
        reset.Margin = new(6,0,0,0);
        Add(actions, reset, 1);
        Dock(root, actions, Side.Bottom);
        if (!watchMode)
        {
            var inputs = timerInputs = new TextBox[3];
            var fields = Columns(-1,-1,-1);
            int t = Pref.TimerSeconds;
            int[] values = [t / 3600, t / 60 % 60, t % 60];
            string[] units = [T("ч","h"), T("мин","min"), T("с","s")];
            for (int i = 0; i < 3; i++)
            {
                int index = i;
                var cell = Columns(-1,0);
                cell.Margin = new(3,0,3,0);
                var input = inputs[i] = new TextBox
                {
                    Text = values[i].ToString("00"), FontSize = 14, TextAlignment = TextAlignment.Center,
                    Height = 27, Padding = new(0), MaxLength = 2,
                    ToolTip = T("Введите число или нажмите ↑ и ↓","Type a number or press ↑ and ↓")
                };
                AutomationProperties.SetName(input, units[i]);
                string Proposed(string value) => input.Text.Remove(input.SelectionStart, input.SelectionLength)
                    .Insert(input.SelectionStart,value);
                input.PreviewTextInput += (_, e) => e.Handled = !ValidPart(Proposed(e.Text), index);
                DataObject.AddPastingHandler(input, (_, e) =>
                {
                    if (e.DataObject.GetData(DataFormats.UnicodeText) is not string v ||
                        !ValidPart(Proposed(v),index)) e.CancelCommand();
                });
                input.GotKeyboardFocus += (_, _) => input.SelectAll();
                input.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    if (!input.IsKeyboardFocusWithin) { e.Handled = true; input.Focus(); }
                };
                input.PreviewKeyDown += (_,e) =>
                {
                    if (input.IsReadOnly) return;
                    if (e.Key == Key.Enter) { e.Handled = true; if (CommitDuration()) clockAction?.Focus(); }
                    if (e.Key is not (Key.Up or Key.Down)) return;
                    int.TryParse(input.Text, out int value);
                    input.Text = Math.Clamp(value + (e.Key == Key.Up ? 1 : -1), 0, index == 0 ? 99 : 59).ToString("00");
                    CommitDuration();
                    input.SelectAll();
                    e.Handled = true;
                };
                input.LostKeyboardFocus += (_, e) =>
                {
                    if (e.NewFocus is not TextBox next || !inputs.Contains(next)) CommitDuration();
                };
                Add(cell, input, 0);
                var unit = Text(units[i],11,"Muted");
                unit.Margin = new(4,0,1,0);
                Add(cell, unit, 1);
                Add(fields, cell, i);
            }
            Dock(root, fields, Side.Bottom);
        }
        var face = clockFace = Text("", 38, bold:true);
        face.HorizontalAlignment = HorizontalAlignment.Center;
        face.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        TextOptions.SetTextFormattingMode(face,TextFormattingMode.Ideal);
        var display = new Grid { Margin = new(6,2,6,2) };
        display.Children.Add(face);
        display.SizeChanged += (_,_) => face.FontSize = Math.Clamp(
            Math.Min(display.ActualWidth / 4.65, display.ActualHeight / 1.45), 16, 58);
        lastFace = "";
        root.Children.Add(display);
        Tick();
        return root;
    }
}
