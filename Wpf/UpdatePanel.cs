using System.IO;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    string ChannelPath=>Path.Combine(store.Folder,"channel.txt");
    string? selectedChannel;
    WidgetUpdate.Choice? available;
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
            var result=await WidgetUpdate.FetchCatalog("wpf",Channel,shutdown.Token);
            if(ticket!=checkNumber || shuttingDown) return;
            available=result.Latest(WidgetUpdate.VersionText);
            updateInfo=available==null ? T("Обновлений нет","Up to date") :
                T("Проверена подпись · ","Signature verified · ")+available.Item.Date;
        }
        catch(Exception ex)
        {
            if(ticket!=checkNumber || shuttingDown) return;
            updateInfo="Не удалось проверить. "+ex.Message;
        }
        refreshUpdate?.Invoke();
    }
    FrameworkElement UpdatePanel(Func<Task<bool>> saveDraft)
    {
        var box=new StackPanel();
        var controls = new StackPanel();
        var versions = new StackPanel { Visibility = Visibility.Collapsed };
        box.Children.Add(controls);
        box.Children.Add(versions);
        CancellationTokenSource? activeBrowse = null;
        void CloseVersions()
        {
            versions.Visibility = Visibility.Collapsed;
            var request = activeBrowse;
            activeBrowse = null;
            request?.Cancel();
        }
        async void Select(string channel)
        {
            if(installing || Channel == channel) return;
            try
            {
                Storage.Atomic(ChannelPath,System.Text.Encoding.UTF8.GetBytes(channel));
                CloseVersions();
                selectedChannel=channel;
                available=null;
                updateInfo="";
                Render();
                await CheckChannel();
            }
            catch(Exception e) { MessageBox.Show(this,e.Message); }
        }
        async void Install(WidgetUpdate.Choice release)
        {
            if(installing || offline || release!=available || release.Channel!=Channel) return;
            if (WidgetUpdate.IsRollback(release.Item.Version) &&
                MessageBox.Show(this,T($"Откатить виджет до {release.Item.Version} ({release.Channel})? Перед заменой будет сохранена копия данных.",
                    $"Roll back to {release.Item.Version} ({release.Channel})? Your data will be backed up first."),
                    Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            var decision=MessageBox.Show(this,T(
                "Установить обновление и перезапустить виджет? Да — сохранить настройки. Нет — отбросить черновик. Отмена — остаться здесь.",
                "Install and restart? Yes saves your settings. No discards the draft. Cancel stays here."),
                Title,MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
            if(decision==MessageBoxResult.Cancel) return;
            CloseVersions();
            installing=true;
            checkNumber++;
            try
            {
                if(decision==MessageBoxResult.Yes ? !await saveDraft() : !Save()) return;
                if(shuttingDown || release.Channel!=Channel) return;
                updateInfo=T("Подготовка…","Preparing…");
                refreshUpdate?.Invoke();
                await WidgetUpdate.Stage(release,shutdown.Token);
                exiting=true;
                Close();
            }
            catch(Exception e)
            {
                updateInfo=e.Message;
                if(!settings && !shuttingDown) MessageBox.Show(this,updateInfo,Title);
            }
            finally
            {
                installing=false;
                refreshUpdate?.Invoke();
            }
        }

        async void Browse()
        {
            if (versions.Visibility == Visibility.Visible) { CloseVersions(); return; }
            if (installing) return;
            versions.Visibility = Visibility.Visible;
            versions.Children.Clear();
            versions.Children.Add(Paragraph(T("Загрузка…","Loading…"),"Muted",11));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            activeBrowse = timeout;
            var token = timeout.Token;
            async Task<(string Title, WidgetUpdate.Verified? Data)> Query(string generation,string channel)
            {
                string name = (generation=="wpf" ? "C# " : "Python ")+channel;
                try
                {
                    if(!offline) return (name+T(" · кэш"," · cache"),await Task.Run(()=>WidgetUpdate.CachedCatalog(generation,channel),token));
                }
                catch(Exception) { }
                try
                {
                    if(!offline && !token.IsCancellationRequested) return (name,await WidgetUpdate.FetchCatalog(generation,channel,token));
                }
                catch(Exception) { }
                return (name,null);
            }
            try
            {
                var catalogs = await Task.WhenAll(Query("wpf","beta"),Query("wpf","stable"),Query("python","stable"));
                if(!box.IsLoaded || activeBrowse != timeout) return;
                versions.Children.Clear();
                foreach(var (name, data) in catalogs)
                {
                    versions.Children.Add(Paragraph(name,"Ink",12));
                    if(data==null)
                    {
                        versions.Children.Add(Paragraph(T("Нет проверенного каталога","No verified catalog"),"Muted",11));
                        continue;
                    }
                    foreach(var choice in data.Choices.OrderByDescending(c=>WidgetUpdate.Parse(c.Item.Version)))
                    {
                        string compatibility=choice.Historical ? T("Только справка","History only") :
                            choice.SideBySide ? T("Нужен загрузчик","Launcher required") :
                            choice.Item.Version==WidgetUpdate.VersionText ? T("Установлена","Installed") :
                            WidgetUpdate.CanInstall(choice.Item.Version)
                                ? T("Совместима","Compatible") : T("Несовместима","Incompatible");
                        if(!choice.Historical && !choice.SideBySide && choice.Channel==Channel &&
                            WidgetUpdate.CanInstall(choice.Item.Version))
                            versions.Children.Add(Chip(T("Выбрать ","Select ")+choice.Item.Label,()=>{
                                if(installing || choice.Channel!=Channel) return;
                                checkNumber++;
                                available=choice;
                                updateInfo=T("Выбрана версия ","Selected ")+choice.Item.Label;
                                Render();
                                box.BringIntoView();
                            }));
                        versions.Children.Add(Paragraph($"{choice.Item.Label} · {choice.Item.Date} · {compatibility}","Muted",11));
                    }
                }
            }
            finally { if (activeBrowse == timeout) activeBrowse = null; }
        }
        void Render()
        {
            controls.Children.Clear();
            controls.Children.Add(Paragraph(T("Установлена ","Installed ")+WidgetUpdate.Label,"Ink",12));
            var choices=Columns(-1,-1);
            foreach(var (channel,title,col) in new[]{("stable",T("Стабильный","Stable"),0),("beta",T("Бета","Beta"),1)})
            {
                var segment=ActionButton(title,()=>Select(channel),primary:Channel==channel);
                segment.Height=30;
                segment.Padding=new(1);
                segment.Margin=new(0);
                segment.IsEnabled=!installing;
                Add(choices,segment,col);
            }
            controls.Children.Add(choices);
            controls.Children.Add(Paragraph(T("Канал сохраняется сразу","Channel saved immediately"),"Muted",11));
            if(File.Exists(Path.Combine(WidgetUpdate.Root,".widget-update-failed")))
                controls.Children.Add(Paragraph(T("Последняя установка завершилась ошибкой.",
                    "The last installation failed."),"Warning",11));
            if(updateInfo!="") controls.Children.Add(Paragraph(updateInfo,"Muted",11));
            if(!installing)
            {
                controls.Children.Add(ActionButton(T("Проверить обновления","Check for updates"),()=>_=CheckChannel()));
                if(available is {} release) controls.Children.Add(ActionButton(T("Установить ","Install ")+release.Item.Label,()=>Install(release),primary:true));
                controls.Children.Add(ActionButton(T("Выбрать версию","Choose version"),Browse));
            }
        }
        refreshUpdate=Render;
        box.Unloaded+=(_,_)=>{CloseVersions(); if(refreshUpdate==Render) refreshUpdate=null;};
        Render();
        return box;
    }
}
