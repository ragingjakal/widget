using System.IO;
using Microsoft.Win32;
using static DesktopWidget.MidwayData;
using Side=System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    void TryAction(Action action)
    {
        try { action(); }
        catch(Exception e)
        {
            MessageBox.Show(this,e.Message.Length>480?e.Message[..480]+"…":e.Message,"Dota 2",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    bool ConfirmBuild(string text)=>MessageBox.Show(this,text,"Dota 2",MessageBoxButton.YesNo,
        MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    void DataTools(MidwayData data,StackPanel body,Action back)
    {
        if(data.Warning!="") body.Children.Add(Paragraph(data.Warning,"Warning"));
        body.Children.Add(Paragraph(T("Мета • версия 2 • обновляется вручную","Meta • v2 • manual updates"),"Gain"));
        void ButtonRow(string label,Action action)=>body.Children.Add(Chip(label,()=>TryAction(action)));
        void Export(bool meta)
        {
            var dialog=new SaveFileDialog { Filter="JSON|*.json",FileName=meta?"my-meta.json":"my-builds.json" };
            if(dialog.ShowDialog(this)==true) data.Export(dialog.FileName,meta);
        }
        void Import(bool meta)
        {
            var dialog=new OpenFileDialog { Filter="JSON|*.json;*.bak|Все файлы|*.*" };
            if(dialog.ShowDialog(this)!=true) return;
            if(meta) Preview(data.ReadMeta(dialog.FileName));
            else
            {
                var patch=data.ReadPresets(dialog.FileName);
                if(patch.Heroes.Count==0) throw new InvalidDataException("Нет пресетов для импорта.");
                var next=new Presets(1,new(data.Mine.Heroes));
                foreach(var pair in patch.Heroes) next.Heroes[pair.Key]=pair.Value;
                if(!ConfirmBuild("Заменить личные сборки этих героев?\n"+string.Join(", ",patch.Heroes.Keys))) return;
                data.SaveMine(next,true);
                back();
            }
        }
        void Preview(Meta patch)
        {
            var changes=patch.Heroes.Where(pair=>
                System.Text.Json.JsonSerializer.Serialize(pair.Value)!=System.Text.Json.JsonSerializer.Serialize(data.Current.Heroes[pair.Key])).ToArray();
            if(changes.Length==0) { MessageBox.Show(this,"Изменений нет.","Dota 2"); return; }
            body.Children.Clear();
            if(body.Parent is ScrollViewer scroll) scroll.ScrollToTop();
            body.Children.Add(Paragraph($"Изменится героев: {changes.Length}. Личные сборки сохранятся. Проверьте источники.","Warning"));
            void Accept()
            {
                data.Update(patch);
                back();
            }
            ButtonRow("Применить с резервной копией",Accept);
            ButtonRow("Отмена",back);
            foreach(var (name,guide) in changes)
            {
                var old=data.Current.Heroes[name];
                var before=old.Variants().SelectMany(v=>v.Picks()).Select(p=>p.Name);
                var after=guide.Variants().SelectMany(v=>v.Picks()).Select(p=>p.Name);
                body.Children.Add(Paragraph(name+"  ·  "+old.Patch+" → "+guide.Patch+"\n"+old.Date+" → "+guide.Date,"Gain"));
                body.Children.Add(Paragraph(old.Title+" → "+guide.Title));
                var removed=before.Except(after).ToArray();
                var added=after.Except(before).ToArray();
                if(removed.Length>0) body.Children.Add(Paragraph("− "+string.Join(", ",removed),"Loss"));
                if(added.Length>0) body.Children.Add(Paragraph("+ "+string.Join(", ",added),"Gain"));
                foreach(var option in guide.Variants())
                {
                    body.Children.Add(Paragraph(option.Title+" · "+option.Id+" · "+option.Patch+" · "+option.Date,"Gain"));
                    body.Children.Add(Paragraph(string.Join(" → ",option.Picks().Select(p=>p.Name))+"\n"+option.Cogs+"\n"+option.Early+"\n"+option.Hard+"\n"+option.Uncertainty));
                    body.Children.Add(Paragraph(option.Victory+" "+option.Report+"\n"+string.Join("\n",option.Sources),"Muted",11));
                }
            }
        }
        ButtonRow(T("Скопировать промпт","Copy prompt"),()=>{
            Clipboard.SetText(Prompt());
            MessageBox.Show(this,T("Промпт скопирован","Prompt copied"),"Dota 2");
        });
        ButtonRow(T("Импорт меты JSON","Import meta JSON"),()=>Import(true));
        ButtonRow(T("Вставить мету JSON","Paste meta JSON"),()=>
        {
            body.Children.Clear();
            if(body.Parent is ScrollViewer scroll) scroll.ScrollToTop();
            var input=new TextBox
            {
                MinHeight=120, Height=170, AcceptsReturn=true, FontFamily=new FontFamily("Consolas"),
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto
            };
            System.Windows.Automation.AutomationProperties.SetName(input,T("Мета JSON","Meta JSON"));
            body.Children.Add(input);
            ButtonRow(T("Предпросмотр","Preview"),()=>Preview(data.ReadPastedMeta(input.Text)));
            ButtonRow(T("Отмена","Cancel"),back);
            input.Focus();
        });
        ButtonRow(T("Экспорт меты","Export meta"),()=>Export(true));
        if(File.Exists(data.Active+".bak")) ButtonRow(T("Откат","Rollback"),()=>Preview(data.ReadMeta(data.Active+".bak")));
        ButtonRow(T("Из комплекта","Restore bundled"),()=>Preview(data.ReadMeta(Bundled("dota-meta.json"))));
        body.Children.Add(Paragraph(T("Личные сборки","My builds")+"  ·  "+data.Mine.Heroes.Count,"Gain"));
        ButtonRow(T("Импорт личных сборок","Import presets"),()=>Import(false));
        ButtonRow(T("Экспорт личных сборок","Export presets"),()=>Export(false));
        body.Children.Add(Paragraph(data.Folder,"Muted",10.5));
    }

    void EditBuild(MidwayData data,DockPanel root,string hero,Guide selected,Action back)
    {
        var draft=new List<Pick>(data.Mine.Heroes.GetValueOrDefault(hero)??selected.Picks());
        var choices=Types.SelectMany(t=>data.Catalog[t].Keys.Select(n=>new Pick(t,n)))
            .Concat(data.Mine.Heroes.Values.SelectMany(list=>list)).Concat(draft);
        var index=new MidwaySearch.Index(data,choices);
        string type="items",query="";
        var body=new StackPanel();
        var scroll=Scroll(body);
        var menu=new Grid();
        void Save(bool reset)
        {
            TryAction(()=>{
                var next=new Presets(1,new(data.Mine.Heroes));
                if(reset)
                {
                    if(!ConfirmBuild("Удалить личную сборку "+hero+" и вернуться к рекомендации?")) return;
                    next.Heroes.Remove(hero);
                }
                else
                {
                    if(draft.Count==0) throw new InvalidDataException("Добавьте позицию или выберите сброс.");
                    next.Heroes[hero]=draft;
                }
                data.SaveMine(next);
                back();
            });
        }
        void Draw()
        {
            root.Children.Clear();
            menu=Columns(-1,0,0);
            Add(menu,Text(hero,12,bold:true),0);
            Add(menu,Chip(T("Отмена","Cancel"),back),1);
            Add(menu,Chip(T("Сохранить","Save"),()=>Save(false),true),2);
            Dock(root,menu,Side.Top);
            root.Children.Add(scroll);
            body.Children.Clear();
            var tabs=new WrapPanel();
            var search=new TextBox { Height=27,MaxLength=80,Text=query };
            var results=new StackPanel();
            body.Children.Add(tabs);
            body.Children.Add(search);
            body.Children.Add(results);
            var positions=new StackPanel();
            void RefreshList()
            {
                positions.Children.Clear();
                for(int i=0;i<draft.Count;i++)
                {
                    int slot=i;
                    var row=Columns(-1,27,27,27);
                    Add(row,PickLine(data,draft[i],true),0);
                    void Move(int direction)
                    {
                        int target=slot+direction;
                        if(direction==0) draft.RemoveAt(slot);
                        else if(target>=0 && target<draft.Count) (draft[slot],draft[target])=(draft[target],draft[slot]);
                        RefreshList();
                    }
                    Add(row,ActionButton("↑",()=>Move(-1),"Выше"),1);
                    Add(row,ActionButton("↓",()=>Move(1),"Ниже"),2);
                    Add(row,ActionButton("×",()=>Move(0),"Удалить"),3);
                    positions.Children.Add(Card(row,"Field",2));
                }
            }
            void Insert(Pick pick)
            {
                if(draft.Count>=48) { MessageBox.Show(this,"Максимум 48 позиций"); return; }
                draft.Add(pick);
                RefreshList();
                search.Clear();
                scroll.ScrollToBottom();
            }
            void Suggest(bool browse=false)
            {
                results.Children.Clear();
                if(!browse && string.IsNullOrWhiteSpace(query))
                {
                    results.Children.Add(Chip(T("Введите название или откройте список","Type or browse"),()=>Suggest(true)));
                    return;
                }
                if(browse) results.Children.Add(Chip(T("Свернуть","Collapse"),()=>Suggest()));
                foreach(var pick in index.Find(query,type).Take(browse?int.MaxValue:6))
                {
                    var b=ActionButton(PickLine(data,pick),()=>Insert(pick),pick.Name);
                    b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    results.Children.Add(b);
                }
                if(results.Children.Count==0) results.Children.Add(Paragraph("Нет совпадений","Muted"));
            }
            void Tabs()
            {
                tabs.Children.Clear();
                foreach(string t in Types) tabs.Children.Add(Chip(Category(t),()=>{type=t;Tabs();Suggest();search.Focus();},type==t));
            }
            Tabs();
            search.TextChanged+=(_,_)=>{query=search.Text;Suggest();};
            Suggest();
            body.Children.Add(Chip(T("＋ Добавить вручную","＋ Add custom"),Manual));
            body.Children.Add(Paragraph(T("Моя сборка · порядок выбора","My build · priority"),"Gain"));
            body.Children.Add(positions);
            RefreshList();
            body.Children.Add(Chip(T("Сброс к рекомендации","Reset to guide"),()=>Save(true)));
            scroll.ScrollToTop();
        }
        void Manual()
        {
            body.Children.Clear();
            menu.Visibility=Visibility.Collapsed;
            var name=new TextBox {Text=query,MaxLength=96,Height=27};
            var note=new TextBox {Height=52,MaxLength=360,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true};
            body.Children.Add(Paragraph(Category(type)+" · название"));
            body.Children.Add(name);
            body.Children.Add(Paragraph("Заметка"));
            body.Children.Add(note);
            string image="";
            var preview=new Image { Height=36 };
            body.Children.Add(Chip("Свой PNG · до 128 КиБ, 512×512",()=>TryAction(()=>{
                var dialog=new OpenFileDialog {Filter="PNG|*.png"};
                if(dialog.ShowDialog(this)!=true) return;
                using var f=File.OpenRead(dialog.FileName);
                if(f.Length>131072) throw new InvalidDataException("PNG больше 128 КиБ");
                byte[] bytes=new byte[(int)f.Length];
                f.ReadExactly(bytes);
                preview.Source=Decode(bytes);
                image=Convert.ToBase64String(bytes);
            })));
            body.Children.Add(preview);
            body.Children.Add(Chip("Добавить в сборку",()=>TryAction(()=>{
                if(string.IsNullOrWhiteSpace(name.Text)||draft.Count>=48) throw new InvalidDataException("Введите название. Максимум 48 позиций.");
                draft.Add(new(type,name.Text.Trim(),note.Text.Trim(),image));
                query="";
                Draw();
                scroll.ScrollToBottom();
            }),true));
            body.Children.Add(Chip("Назад",Draw));
            scroll.ScrollToTop();
        }
        Draw();
    }
}
