using System.Globalization;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using Side = System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed record Reminder(string Text, DateTimeOffset Due, bool Notified = false);

internal sealed partial class MainWindow
{
    readonly DispatcherTimer reminderTimer = new();
    Action? refreshReminders;

    void CheckReminders()
    {
        reminderTimer.Stop();
        if (shuttingDown || !Pref.Modules.Contains("reminders")) return;
        var now = DateTimeOffset.Now;
        int due = 0;
        DateTimeOffset? next = null;
        for (int i = 0; i < profile.Reminders.Count; i++)
        {
            var item = profile.Reminders[i];
            if (item.Notified) continue;
            if (item.Due <= now)
            {
                profile.Reminders[i] = item with { Notified = true };
                due++;
            }
            else if (next == null || item.Due < next) next = item.Due;
        }
        if (due > 0)
        {
            Save();
            if (VisualActive) refreshReminders?.Invoke();
            if (!offline)
            {
                System.Media.SystemSounds.Exclamation.Play();
                // Не показываем содержимое личных записей в уведомлении на рабочем столе.
                tray?.ShowBalloonTip(5000, NameOf("reminders"),
                    T($"Пора проверить напоминания ({due})",$"Reminders due ({due})"),
                    System.Windows.Forms.ToolTipIcon.Info);
            }
        }
        if (next != null)
        {
            reminderTimer.Interval = TimeSpan.FromSeconds(Math.Clamp((next.Value - now).TotalSeconds,1,60));
            reminderTimer.Start();
        }
    }

    FrameworkElement RemindersView()
    {
        var root = new DockPanel();
        var list = new StackPanel();
        var scroll = Scroll(list);
        var add = ActionButton(T("+  Напоминание","+  Reminder"),Edit, primary:true);
        add.Margin = new(0,2,0,4);
        Dock(root,add,Side.Top);
        root.Children.Add(scroll);

        void Draw()
        {
            list.Children.Clear();
            if (profile.Reminders.Count == 0)
                list.Children.Add(Empty(T("Пока нет напоминаний","No reminders yet")));
            foreach (var item in profile.Reminders.OrderBy(r => r.Due))
            {
                var row = Columns(-1,0,0);
                var content = new StackPanel();
                var label = Text(item.Text,12,bold:true);
                label.TextWrapping = TextWrapping.Wrap;
                content.Children.Add(label);
                string date = item.Due.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
                content.Children.Add(Text((item.Notified ? T("Пора · ","Due · ") : "") + date,11,
                    item.Notified ? "Ink" : "Muted"));
                Add(row,content,0);
                var later = ActionButton("+10",() =>
                {
                    int i = profile.Reminders.IndexOf(item);
                    if (i < 0) return;
                    profile.Reminders[i] = item with { Due = DateTimeOffset.Now.AddMinutes(10), Notified = false };
                    Save();
                    CheckReminders();
                    Draw();
                },T("Через 10 минут от текущего времени","In 10 minutes from now"));
                Add(row,later,1);
                Add(row,Tool("\uE73E",T("Выполнить и убрать","Complete and remove"),() =>
                {
                    profile.Reminders.Remove(item);
                    Save();
                    CheckReminders();
                    Draw();
                }),2);
                var tile = Card(row);
                tile.Margin = new(0,0,2,4);
                list.Children.Add(tile);
            }
        }

        void Edit()
        {
            root.Children.Clear();
            var editor = new StackPanel();
            var text = new TextBox { Height = 27, MaxLength = 200 };
            var time = new TextBox { Height = 27, Margin = new(0,3,0,3) };
            AutomationProperties.SetName(text,T("Текст напоминания","Reminder text"));
            const string format = "dd.MM.yyyy HH:mm";
            var hint = Text(T("Дата и время · ДД.ММ.ГГГГ ЧЧ:ММ","Local time · DD.MM.YYYY HH:MM"),10.5,"Muted");
            AutomationProperties.SetName(time,hint.Text);
            editor.Children.Add(text);
            editor.Children.Add(hint);
            editor.Children.Add(time);
            void Preset(int minutes) => time.Text = DateTime.Now.AddMinutes(minutes).ToString(format,CultureInfo.InvariantCulture);
            Preset(15);
            var quick = Columns(-1,-1,-1);
            int col = 0;
            foreach (int minutes in new[]{10,30,60})
                Add(quick,ActionButton($"+{minutes} " + T("мин","min"),()=>Preset(minutes)),col++);
            editor.Children.Add(quick);
            var error = Text("",11,"Muted");
            error.TextWrapping = TextWrapping.Wrap;
            error.Visibility = Visibility.Collapsed;
            editor.Children.Add(error);
            void Create()
            {
                string value = text.Text.Trim();
                if (value.Length == 0 ||
                    !DateTime.TryParseExact(time.Text.Trim(),format,CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) ||
                    TimeZoneInfo.Local.IsInvalidTime(date) || date <= DateTime.Now)
                {
                    error.Text = T("Введите текст и время в будущем","Enter text and a future time");
                    error.Visibility = Visibility.Visible;
                    return;
                }
                profile.Reminders.Add(new(value,new DateTimeOffset(date)));
                Save();
                CheckReminders();
                ShowPage(-1);
            }
            var actions = Columns(-1,-1);
            actions.Margin = new(0,4,0,0);
            Add(actions,ActionButton(T("Назад","Back"),()=>ShowPage(-1)),0);
            Add(actions,ActionButton(T("Добавить","Add"),Create,primary:true),1);
            editor.Children.Add(actions);
            editor.PreviewKeyDown += (_,e) =>
            {
                if (e.Key == Key.Enter && e.OriginalSource is TextBox) { e.Handled = true; Create(); }
                else if (e.Key == Key.Escape) { e.Handled = true; ShowPage(-1); }
            };
            root.Children.Add(Scroll(editor));
            text.Focus();
        }
        refreshReminders = Draw;
        Draw();
        return root;
    }
}
