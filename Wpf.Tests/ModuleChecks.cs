using System.Windows.Threading;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task CheckLayouts()
    {
        var before=Pref.Copy();
        Assert(!Pref.ClipConsent && !Pref.ClipBackground && !listening,"no implicit clipboard consent");
        Assert(!Pref.NameLayout(" ",true) && !Pref.NameLayout("test",false),"protected default");
        Assert(Pref.NameLayout("  Игры  ",true),"create");
        var games = Pref.LayoutId;
        Pref.SetLayout(["dota","notes","split","timer"],["dota","timer"]);
        Assert(Pref.Modules.SequenceEqual(["dota","timer"]) && !Pref.CurrentLayout.Order.Contains("split"),"migrate");
        Assert(Pref.NameLayout("Work",true,true) && !Pref.NameLayout("иГрЫ",true),"duplicate name");
        Pref.SetLayout(["tasks","notes"],["notes","tasks"]);
        Assert(Pref.NameLayout("Работа",false),"rename");
        var work=Pref.LayoutId;
        profile.Notes="fixture";
        Pref.ClipPaused=true;
        Remember(new("fixture"));
        countdown.Start();
        SwitchLayout(games);
        Assert(active=="dota" && Pref.Modules.SequenceEqual(["dota","timer"]),"fallback");
        SwitchLayout(work);
        Assert(active=="tasks" && tabs.Keys.SequenceEqual(["tasks","notes"]),"switch");
        Assert(Pref.Theme==before.Theme && Pref.ClipPaused && !listening && history.Count==1 &&
            countdown.IsRunning && profile.Notes=="fixture","shared state");
        countdown.Reset();
        var copy=store.Load().Settings;
        Assert(copy.LayoutId==work && copy.Layouts.Count==3,"persistent");
        copy.DeleteLayout();
        copy.DeleteLayout();
        Assert(copy.LayoutId=="default" && copy.Layouts.Count==2 && Pref.Layouts.Count==3,"delete and isolation");
        Width=280;
        Height=320;
        OpenSettings();
        await Task.Delay(390);
        void Click(string caption) => All<Button>(current!).First(b=>b.Content as string==caption ||
            b.ToolTip as string==caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("Вниз · Задачи");
        UpdateLayout();
        Click("Назад");
        await Task.Delay(350);
        Assert(Pref.Modules[0]=="tasks","cancel reorder");
        OpenSettings();
        await Task.Delay(350);
        Click("Вниз · Задачи");
        UpdateLayout();
        Click("Сохранить");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Assert(!settings && store.Load().Settings.Modules.SequenceEqual(["notes","tasks"]),"persist reorder");
        SwitchLayout("default");
        Assert(Pref.Modules.SequenceEqual(before.Modules),"default intact");
    }
}
