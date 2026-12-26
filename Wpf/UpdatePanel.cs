using System.IO;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    string ChannelPath=>Path.Combine(store.Folder,"channel.txt");
    string? selectedChannel;
    WidgetUpdate.Release? available;
    string updateInfo="";
    Action? refreshUpdate;
    int checkNumber;
    bool installing;

    string Channel
    {
        get
        {
            if(selectedChannel==null)
            {
                selectedChannel=WidgetUpdate.Beta?"beta":"stable";
                try
                {
                    if(File.Exists(ChannelPath) && File.ReadAllText(ChannelPath).Trim() is var saved && saved is ("stable" or "beta"))
                        selectedChannel=saved;
                }
                catch(Exception) {}
            }
            return selectedChannel!;
        }
    }
    async Task CheckChannel()
    {
        if(offline || installing) return;
        int ticket=++checkNumber;
        available=null;
        updateInfo="Проверка…";
        refreshUpdate?.Invoke();
        try
        {
            var result=await WidgetUpdate.Check(Channel,shutdown.Token);
            if(ticket!=checkNumber) return;
            updateInfo="В канале "+result.Version.Replace(".0-e.",".e");
            if(WidgetUpdate.Available(result)) available=result;
            else updateInfo+=" · обновлений нет";
        }
        catch(Exception ex)
        {
            if(ticket!=checkNumber) return;
            updateInfo="Не удалось проверить. "+ex.Message;
        }
        refreshUpdate?.Invoke();
    }
    FrameworkElement UpdatePanel()
    {
        var box=new StackPanel();
        async void Select(string channel)
        {
            if(installing) return;
            try
            {
                Directory.CreateDirectory(store.Folder);
                File.WriteAllText(ChannelPath,channel);
                selectedChannel=channel;
                await CheckChannel();
            }
            catch(Exception e) { MessageBox.Show(this,e.Message); }
        }
        async void Install(WidgetUpdate.Release? release)
        {
            if(installing || offline || !ConfirmBuild("Виджет закроется и запустится снова. Несохранённые изменения настроек будут потеряны. Продолжить?")) return;
            if(!Save()) return;
            installing=true;
            checkNumber++;
            updateInfo="Подготовка…";
            refreshUpdate?.Invoke();
            try
            {
                await WidgetUpdate.Stage(release,shutdown.Token);
                exiting=true;
                Close();
            }
            catch(Exception e)
            {
                installing=false;
                updateInfo=e.Message;
                refreshUpdate?.Invoke();
            }
        }
        void Render()
        {
            box.Children.Clear();
            box.Children.Add(Paragraph("Установлена "+WidgetUpdate.Label+" · канал сохраняется сразу","Muted",11));
            var choices=new WrapPanel();
            choices.Children.Add(Chip("Стабильный",()=>Select("stable"),Channel=="stable"));
            choices.Children.Add(Chip("Бета",()=>Select("beta"),Channel=="beta"));
            box.Children.Add(choices);
            box.Children.Add(Paragraph(updateInfo,"Muted",11));
            if(!installing)
            {
                box.Children.Add(Chip("Проверить обновления",()=>_=CheckChannel()));
                if(available is {} release) box.Children.Add(Chip("Установить "+release.Version.Replace(".0-e.",".e"),()=>Install(release),true));
                if(WidgetUpdate.CanRollback) box.Children.Add(Chip("Откатить версию",()=>Install(null)));
            }
        }
        refreshUpdate=Render;
        box.Unloaded+=(_,_)=>{if(refreshUpdate==Render) refreshUpdate=null;};
        Render();
        return box;
    }
}
