using System.Windows.Threading;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task CheckLayouts()
    {
        var before=Pref.Copy();
        Assert(Pref.ClipConsent == null && Pref.ClipBackground && !listening,"no implicit clipboard consent");
        profile.Notes="fixture";
        Pref.ClipPaused=true;
        Remember(new("fixture"));
        countdown.Start();
        Width=280;
        Height=320;
        void Click(string caption) => All<Button>(current!).First(b=>b.Content as string==caption ||
            b.ToolTip as string==caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckBox Module(string key)=>All<CheckBox>(current!).Single(b=>b.Content as string==NameOf(key));
        async Task Edit()
        {
            OpenSettings();
            await Task.Delay(390);
            UpdateLayout();
            foreach(var key in Preferences.Tabs)
            {
                var box=Module(key);
                Assert(box.IsChecked==before.Modules.Contains(key),"initial "+key);
                box.IsChecked=false;
            }
        }
        await Edit();
        Module("json").IsChecked=true;
        Click("Назад");
        await Task.Delay(350);
        Assert(!settings && Pref.Modules.SequenceEqual(before.Modules) &&
            store.Load().Settings.Modules.SequenceEqual(before.Modules),"cancel module changes");
        await Edit();
        Click("Сохранить");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(settings && Pref.Modules.SequenceEqual(before.Modules),"reject empty selection");
        foreach(var key in new[]{"json","calculator","tasks","notes"}) Module(key).IsChecked=true;
        Click("Сохранить");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var saved=store.Load();
        string[] expected=["notes","tasks","calculator","json"];
        Assert(!settings && tabs.Keys.SequenceEqual(expected) && saved.Settings.Modules.SequenceEqual(expected),"fixed order");
        Assert(saved.Settings.Theme==before.Theme && saved.Settings.ClipPaused && saved.Settings.ClipConsent != true &&
            !saved.Settings.ClipBackground && !listening && history.Count==1 && countdown.IsRunning &&
            saved.Notes=="fixture" && saved.Settings.City==before.City,"preserve unrelated settings and state");
        countdown.Reset();
    }
}
