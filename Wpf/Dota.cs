using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;
using static DesktopWidget.MidwayData;
using Side=System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    static readonly HttpClient portraits=new(new HttpClientHandler
        { AllowAutoRedirect=false,MaxConnectionsPerServer=3,UseCookies=false })
        {Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=131072};
    readonly Dictionary<string,Task<BitmapSource?>> portraitCache=new();
    readonly HashSet<Action> waitingForImage = new();
    CancellationTokenSource? pageImages;

    void CancelImages(bool leavingPage)
    {
        if (leavingPage) waitingForImage.Clear();
        if (pageImages == null) return;
        pageImages.Cancel();
        pageImages.Dispose();
        pageImages = null;
        foreach (var (key,task) in portraitCache.ToArray())
            if (!task.IsCompletedSuccessfully || task.Result == null) portraitCache.Remove(key);
    }

    string heroQuery="",heroFilter="",selectedHero="";
    bool showMine=true;
    readonly Dictionary<string,string> midwayVariants=new();
    MidwayData? midway;

    async Task<BitmapSource?> FetchIcon(string folder,string asset,CancellationToken cancel)
    {
        try
        {
            var path=Path.Combine(store.Folder,"Midway","icons",folder,asset+".png");
            cancel.ThrowIfCancellationRequested();
            if(File.Exists(path))
                try
                {
                    var existing = await File.ReadAllBytesAsync(path,cancel);
                    cancel.ThrowIfCancellationRequested();
                    return Decode(existing);
                }
                catch(Exception) { /* Re-fetch invalid cache entries. */ }
            if(offline || cancel.IsCancellationRequested) return null;
            var bytes=await portraits.GetByteArrayAsync(
                $"https://cdn.cloudflare.steamstatic.com/apps/dota2/images/dota_react/{folder}/{asset}.png",cancel);
            cancel.ThrowIfCancellationRequested();
            var image=Decode(bytes);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Finish a started cache write. Cancelling halfway could leave a truncated PNG.
                await File.WriteAllBytesAsync(path,bytes,shutdown.Token);
            }
            catch(Exception) { /* A read-only profile can still display the image. */ }
            return image;
        }
        catch(Exception) { return null; }
    }

    Border Art(MidwayData data,Pick pick)
    {
        bool hero=pick.Type=="heroes";
        var box=new Border {Width=hero?42:30,Height=23,CornerRadius=new(4),Background=B("Line"),
            Child=IconText("\uE91B",12,"Muted"),ToolTip=pick.Name};
        if(pick.Png!="") box.Child=new Image { Source=Decode(Convert.FromBase64String(pick.Png)) };
        else if(data.Catalog[pick.Type].GetValueOrDefault(pick.Name)?.Asset is { Length:>0 } asset)
        {
            var folder=hero?"heroes":pick.Type=="augments"?"abilities":"items";
            if(folder=="abilities") box.ToolTip=T("Значок способности • ","Ability icon • ")+pick.Name;
            int version=pageVersion;
            async void Load()
            {
                if (!VisualActive || version!=pageVersion || !box.IsVisible || box.Child is Image) return;
                pageImages ??= CancellationTokenSource.CreateLinkedTokenSource(VisualToken);
                var token=pageImages.Token;
                string key=folder+"/"+asset;
                if(!portraitCache.TryGetValue(key,out var pending))
                    portraitCache[key]=pending=FetchIcon(folder,asset,token);
                var image = await pending;
                if (token.IsCancellationRequested || version!=pageVersion || !box.IsVisible) return;
                waitingForImage.Remove(Load);
                if (image != null) box.Child=new Image { Source=image,Stretch=Stretch.Uniform };
            }
            box.Loaded+=(_,_) =>
            {
                if (version!=pageVersion || box.Child is Image) return;
                waitingForImage.Add(Load);
                if (!resumeTimer.IsEnabled) Load();
            };
            box.Unloaded+=(_,_)=>waitingForImage.Remove(Load);
        }
        return box;
    }
    static TextBlock Paragraph(string text,string color="Ink",double size=12)
    {
        var line=Text(text,size,color);
        line.TextWrapping=TextWrapping.Wrap;
        line.Margin=new(3,3,3,4);
        return line;
    }
    string Category(string type)=>type switch {
        "items"=>T("Предметы","Items"),"relics"=>T("Реликвии","Antiques"),
        "souvenirs"=>T("Сувениры","Souvenirs"),"augments"=>T("Примочки","Augments"),_=>T("Все","All")
    };
    static Button Chip(string label,Action action,bool on=false)
    {
        var b=ActionButton(label,action,primary:on);
        b.FontSize=11;
        b.Margin=new(1);
        if(!on) b.Background=B("Field");
        return b;
    }
    Grid PickLine(MidwayData data,Pick pick,bool category=false)
    {
        var line=Columns(pick.Type=="heroes"?48:36,-1);
        Add(line,Art(data,pick),0);
        var col=new StackPanel();
        col.Children.Add(Paragraph(pick.Name));
        if(category||pick.Note!="") col.Children.Add(Paragraph(
            (category?Category(pick.Type)+"  ":"")+pick.Note,"Muted",10.5));
        Add(line,col,1);
        return line;
    }
    FrameworkElement DotaView()
    {
        try { midway??=new MidwayData(store.Folder); }
        catch(Exception e)
        {
            return Scroll(Paragraph(T("Проверьте файлы рядом с EXE и откройте вкладку заново. ",
                "Check files next to EXE and reopen this tab. ")+e.Message,"Warning"));
        }
        var data=midway;
        var root=new DockPanel();
        var body=new StackPanel();
        var scroller=Scroll(body);
        var heroes=data.Catalog["heroes"];
        var index=new MidwaySearch.Index(data,heroes.Keys.Select(n=>new Pick("heroes",n)));
        void Reset()
        {
            root.Children.Clear();
            body.Children.Clear();
            scroller.ScrollToTop();
        }
        void Header(string title,string action,Action next)
        {
            var row=Columns(-1,0);
            Add(row,Text(title,13,bold:true),0);
            Add(row,Chip(action,next),1);
            Dock(root,row,Side.Top);
        }
        void Section(string title,UIElement content)
        {
            var group=new StackPanel();
            group.Children.Add(Text(title,11,"Muted",true));
            group.Children.Add(content);
            var card=Card(group,"Field",3);
            card.Margin=new(0,1,2,1);
            body.Children.Add(card);
        }
        void ListHeroes()
        {
            Reset();
            selectedHero="";
            Header(T("Балаган безумия","Midway of Madness"),T("Данные","Data"),DataPage);
            var search=new TextBox {Text=heroQuery,MaxLength=60,Height=26};
            var row=Columns(0,-1,0);
            Add(row,Text(T("Герой  ","Hero  ")),0);
            Add(row,search,1);
            Add(row,ActionButton("×",()=>search.Clear()),2);
            Dock(root,row,Side.Top);
            root.Children.Add(scroller);
            var chips=new WrapPanel();
            body.Children.Add(chips);
            var info=Paragraph("","Muted",11);
            body.Children.Add(info);
            var grid=new System.Windows.Controls.Primitives.UniformGrid {Columns=1};
            grid.SizeChanged+=(_,_)=>grid.Columns=Math.Max(1,(int)(grid.ActualWidth/216));
            body.Children.Add(grid);
            void Filter()
            {
                scroller.ScrollToTop();
                grid.Children.Clear();
                chips.Children.Clear();
                foreach(string role in new[]{""}.Concat(heroes.Values.Select(v=>v.Role).Distinct()).Append("★"))
                    chips.Children.Add(Chip(role==""?Category(""):role,()=>{heroFilter=role;Filter();},role==heroFilter));
                foreach(var pick in index.Find(heroQuery))
                {
                    var name=pick.Name;
                    bool mine=data.Mine.Heroes.ContainsKey(name);
                    if(heroFilter=="★"?!mine:heroFilter!=""&&heroes[name].Role!=heroFilter) continue;
                    var line=Columns(48,-1,16);
                    Add(line,Art(data,pick),0);
                    var labels=new StackPanel();
                    labels.Children.Add(Text(name,12,bold:true));
                    labels.Children.Add(Text(data.Current.Heroes[name].Title,10.5,"Muted"));
                    Add(line,labels,1);
                    Add(line,Text(mine?"★":"›",14,"Muted"),2);
                    var button=ActionButton(line,()=>{selectedHero=name;showMine=true;Detail();},name);
                    button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    button.Height=40;
                    var card=Card(button,"Field",2);
                    card.Margin=new(1,2,3,1);
                    grid.Children.Add(card);
                }
                var dates=data.Current.Heroes.Values.Select(h=>h.Date).Order().ToArray();
                info.Text=$"{grid.Children.Count} / {heroes.Count}  ·  "+T("Локальная мета","Local meta")+
                    "  ·  "+dates[0]+(dates[0]==dates[^1]?"":" – "+dates[^1]);
                if(grid.Children.Count==0) info.Text=T("Совпадений нет","No matches");
                if(data.Warning!="") info.Text+="\n"+data.Warning;
            }
            search.TextChanged+=(_,_)=>{heroQuery=search.Text;Filter();};
            search.KeyDown+=(_,e)=>{
                if(e.Key==System.Windows.Input.Key.Enter && grid.Children.Count==1 &&
                    grid.Children[0] is Border {Child:Button b}) b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Filter();
        }

        void Detail()
        {
            Reset();
            var name=selectedHero;
            var primary=data.Current.Heroes[name];
            var guide=primary.Variants().FirstOrDefault(v=>v.Id==midwayVariants.GetValueOrDefault(name))??primary;
            var mine=data.Mine.Heroes.GetValueOrDefault(name);
            bool own=showMine&&mine!=null;
            var menu=Columns(-1,0,0);
            var title=Paragraph(name,"Ink",12);
            Add(menu,title,0);
            void Edit()=>EditBuild(data,root,name,guide,()=>{showMine=true;Detail();});
            Add(menu,Chip(T("Моя сборка","My build"),()=>{
                if(mine==null||own) Edit();
                else { showMine=true;Detail(); }
            },own),1);
            Add(menu,Chip(T("‹ Герои","‹ Heroes"),ListHeroes),2);
            Dock(root,menu,Side.Top);
            if(mine!=null || primary.Alternatives is {Length:>0})
            {
                var variants=new WrapPanel();
                foreach(var option in primary.Variants())
                {
                    var tab=Chip(option.Title,()=>{midwayVariants[name]=option.Id;showMine=false;Detail();},!own&&guide==option);
                    tab.Content=Paragraph(option.Title,!own&&guide==option?"Back":"Ink",11);
                    tab.MaxWidth=208;
                    variants.Children.Add(tab);
                }
                Dock(root,variants,Side.Top);
            }
            root.Children.Add(scroller);
            if(own)
            {
                body.Children.Add(Chip(T("Редактировать","Edit"),Edit));
                Section(T("Личный порядок","My order"),PickList(mine!,true));
                return;
            }
            body.Children.Add(Paragraph("Совет · "+guide.Title+" · "+guide.Patch+" · "+guide.Date,"Gain",11));
            var picks=guide.Picks();
            var items=picks.Where(p=>p.Type=="items").Select((p,i)=>p with {
                Note=(i+1)+" · "+data.Catalog["items"][p.Name].Hint }).ToList();
            if(items.Count>0) Section("Ядро",PickList(items.Take(3),false));
            else Section(Category("items"),Paragraph(T("Нет данных в v1","No item data in v1"),"Muted"));
            if(items.Count>3) Section("По ситуации · нажмите для пояснения",PickList(items.Skip(3),false));
            foreach(var t in new[]{"souvenirs","relics","augments"})
            {
                var filtered=picks.Where(p=>p.Type==t).ToList();
                Section(Category(t),filtered.Count>0?PickList(filtered,false):Paragraph("— Нет данных","Muted"));
            }
            Section(T("Шестерёнки","Cogs"),Paragraph(guide.Cogs==""?"— Нет данных":guide.Cogs));
            Section("D1–3",Paragraph(guide.Early));
            Section("D4–5  /  D6+",Paragraph(guide.Hard));
            Section(T("Что проверено","Evidence"),Paragraph(guide.Uncertainty,"Muted"));
            if(guide.Victory!="") Section(T("Отдельный отчёт о победе","Separate win report"),Paragraph(guide.Victory+"\n"+guide.Report));
            var refs=Paragraph(string.Join("\n",guide.Sources),"Muted",11);
            refs.Visibility=Visibility.Collapsed;
            body.Children.Add(Chip(T("Источники","Sources"),()=>refs.Visibility=refs.IsVisible?Visibility.Collapsed:Visibility.Visible));
            body.Children.Add(refs);
        }
        FrameworkElement PickList(IEnumerable<Pick> list,bool category)
        {
            var grid=new System.Windows.Controls.Primitives.UniformGrid { Columns=2 };
            grid.SizeChanged+=(_,_)=>{
                int columns=Math.Clamp((int)(grid.ActualWidth/142),grid.ActualWidth<205?1:2,4);
                grid.Columns=Math.Max(1,Math.Min(grid.Children.Count,columns));
            };
            foreach(var pick in list)
            {
                var cell=Columns(32,-1);
                Add(cell,Art(data,pick),0);
                var label=Text(pick.Name,11.5);
                label.TextWrapping=TextWrapping.Wrap;
                Add(cell,label,1);
                var tile=new StackPanel();
                string detail=(category?Category(pick.Type)+" ":"")+pick.Note;
                if(string.IsNullOrEmpty(detail)) tile.Children.Add(cell);
                else
                {
                    var hint=Paragraph(detail,"Muted",11);
                    hint.Visibility=category?Visibility.Visible:Visibility.Collapsed;
                    var b=ActionButton(cell,()=>hint.Visibility=hint.IsVisible?Visibility.Collapsed:Visibility.Visible,detail);
                    b.Padding=new(1);
                    b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    tile.Children.Add(b);
                    tile.Children.Add(hint);
                }
                tile.Margin=new(0,1,3,1);
                grid.Children.Add(tile);
            }
            return grid;
        }
        void DataPage()
        {
            Reset();
            Header(T("Локальные данные","Local data"),T("‹ Герои","‹ Heroes"),ListHeroes);
            root.Children.Add(scroller);
            DataTools(data,body,DataPage);
        }
        if(selectedHero!=""&&heroes.ContainsKey(selectedHero)) Detail(); else ListHeroes();
        return root;
    }
}
