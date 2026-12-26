using System.IO;
using System.Windows.Input;
using System.Windows.Automation;

namespace DesktopWidget;

internal sealed record ModuleLayout(string Id, string Name, string[] Order, string[] Visible);

internal sealed partial class Preferences
{
    public List<ModuleLayout> Layouts { get; set; } = [];
    public string LayoutId { get; set; } = "default";
    internal ModuleLayout CurrentLayout => Layouts.First(x=>x.Id==LayoutId);
    static string[] CleanOrder(IEnumerable<string> order) => order.Intersect(Tabs).Union(Tabs).ToArray();
    internal void EnsureLayouts()
    {
        if(Layouts==null || Layouts.Count>32) throw new InvalidDataException("Invalid module profiles");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids=new HashSet<string>();
        for(int i=0;i<Layouts.Count;i++)
        {
            var x=Layouts[i];
            if(x==null || string.IsNullOrWhiteSpace(x.Id) || !ids.Add(x.Id) ||
                string.IsNullOrWhiteSpace(x.Name) || x.Name.Length>36 || !names.Add(x.Name.Trim()) ||
                x.Order==null || x.Visible==null) throw new InvalidDataException("Invalid module profile");
            var order=CleanOrder(x.Order);
            var active=order.Intersect(x.Visible).ToArray();
            Layouts[i]=x with {Name=x.Name.Trim(),Order=order,Visible=active.Length==0?["currency"]:active};
        }
        if(!ids.Contains("default"))
        {
            if(Layouts.Count!=0) throw new InvalidDataException("Missing default layout");
            Layouts.Add(new("default","Default",CleanOrder(Modules),[..Modules]));
        }
        if(!Layouts.Any(x=>x.Id==LayoutId)) LayoutId="default";
        var layout=CurrentLayout;
        // A legacy client can edit the visible projection. Preserve hidden slots.
        if(!Modules.SequenceEqual(layout.Visible))
        {
            var order=layout.Order.ToArray();
            int j=0;
            for(int i=0;i<order.Length;i++)
                if(Modules.Contains(order[i])) order[i]=Modules[j++];
            SetLayout(order,Modules);
        }
    }

    internal void SetLayout(string[] order,string[] visible)
    {
        var all=CleanOrder(order);
        var active=all.Intersect(visible).ToArray();
        if(active.Length==0) throw new InvalidOperationException("Empty layout");
        Layouts[Layouts.IndexOf(CurrentLayout)]=CurrentLayout with {Order=all,Visible=active};
        Modules=[..active];
    }
    internal void ChooseLayout(string id)
    {
        var layout=Layouts.Single(x=>x.Id==id);
        LayoutId=id;
        Modules=[..layout.Visible];
    }
    internal bool NameLayout(string text,bool create,bool duplicate=false)
    {
        string name=text.Trim();
        if(name.Length is 0 or >36 || name.Any(char.IsControl) ||
           Layouts.Any(x=>(create || x.Id!=LayoutId) && x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)) ||
           name.Equals("Основной",StringComparison.OrdinalIgnoreCase)) return false;
        if(!create)
        {
            if(LayoutId=="default") return false;
            Layouts[Layouts.IndexOf(CurrentLayout)]=CurrentLayout with {Name=name};
            return true;
        }
        if(Layouts.Count>=32) return false;
        string id=Guid.NewGuid().ToString("N");
        Layouts.Add(new(id,name,duplicate?[..CurrentLayout.Order]:[..Tabs],duplicate?[..Modules]:[..StandardTabs]));
        ChooseLayout(id);
        return true;
    }
    internal void DeleteLayout()
    {
        if(LayoutId=="default") return;
        Layouts.Remove(CurrentLayout);
        ChooseLayout("default");
    }
}

internal sealed partial class MainWindow
{
    string LayoutName(ModuleLayout x) => x.Id=="default" ? T("Основной","Default") : x.Name;
    void SwitchLayout(string id)
    {
        if(settings || viewOnly || id==Pref.LayoutId) return;
        var old=Pref;
        var next=old.Copy();
        next.ChooseLayout(id);
        profile.Settings=next;
        if(!Save()){ profile.Settings=old; return; }
        if(!Pref.Modules.Contains(active)) active=Pref.Modules[0];
        chart=null;
        RenderShell();
        ShowPage();
        Listen();
        CheckReminders();
        Refresh();
    }

    Button LayoutMenu()
    {
        var b=Tool("\uE8A9",T("Профиль модулей","Module profile"),()=>{});
        b.Click+=(_,_)=>{
            var menu=new ContextMenu {PlacementTarget=b};
            foreach(var x in Pref.Layouts)
            {
                var item=new MenuItem{Header=LayoutName(x),IsChecked=x.Id==Pref.LayoutId};
                item.Click+=(_,_)=>SwitchLayout(x.Id);
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        };
        return b;
    }

    FrameworkElement ModulePicker(Preferences draft,Dictionary<string,CheckBox> boxes)
    {
        draft.EnsureLayouts();
        var panel=new StackPanel{MaxWidth=480};
        var picker=new ComboBox{Height=28};
        AutomationProperties.SetName(picker,T("Профиль модулей","Module profile"));
        panel.Children.Add(Paragraph(T("Профиль и новое имя","Profile and new name"),"Muted",11));
        var name=new TextBox{Height=28,MaxLength=36,ToolTip=T("Имя профиля","Profile name")};
        var note=Paragraph("", "Warning",11);
        var tools=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
        var query=new TextBox{Height=28,ToolTip=T("Поиск модуля","Search modules")};
        AutomationProperties.SetName(query,query.ToolTip.ToString()!);
        var categories=new ComboBox{Height=28,ItemsSource=new[]{T("Все","All"),T("Работа","Work"),T("Данные","Data"),T("Система","System"),T("Игры","Games")},SelectedIndex=0,MinWidth=80};
        var searchHint=Paragraph(T("Поиск по модулям","Search modules"),"Muted",11);
        var filters=Columns(-1,0);
        Add(filters,query,0);
        Add(filters,categories,1);
        var rows=new StackPanel();
        var summary=Text("",11,"Muted");
        string? dragging=null;
        var reset=ActionButton(T("Сбросить порядок","Reset order"),()=>{draft.SetLayout(Preferences.Tabs,draft.Modules);Render();});
        foreach(UIElement e in new UIElement[]{picker,name,tools,note,searchHint,filters,summary,rows,reset}) panel.Children.Add(e);
        bool changing=false;
        int Category(string id)=>id switch{
            "currency" or "weather" or "crypto"=>2,"system" or "network"=>3,
            "dota" or "fortnite" or "minecraft"=>4,_=>1};
        foreach(var id in Preferences.Tabs)
        {
            var b=Check(NameOf(id),false);
            boxes.Add(id,b);
            b.Click+=(_,_)=>{
                var enabled=draft.CurrentLayout.Order.Where(x=>boxes[x].IsChecked==true).ToArray();
                if(enabled.Length==0)
                {
                    b.IsChecked=true;
                    note.Text=T("Оставьте хотя бы одну вкладку","Keep at least one tab");
                    return;
                }
                note.Text="";
                draft.SetLayout(draft.CurrentLayout.Order,enabled);
                Render();
            };
        }

        void Move(string id,string target)
        {
            if(id==target || !draft.Modules.Contains(id) || !draft.Modules.Contains(target)) return;
            var order=draft.CurrentLayout.Order.ToList();
            var active=draft.Modules.ToList();
            int destination=active.IndexOf(target);
            active.Remove(id);
            active.Insert(destination,id);
            int next=0;
            for(int i=0;i<order.Count;i++) if(active.Contains(order[i])) order[i]=active[next++];
            draft.SetLayout(order.ToArray(),active.ToArray());
            Render();
            boxes[id].Focus();
            boxes[id].BringIntoView();
        }

        void Render()
        {
            rows.Children.Clear();
            foreach(var b in boxes.Values)
                if(b.Parent is Panel old) old.Children.Remove(b);
            summary.Text=T("Выбрано ","Selected ")+draft.Modules.Length+" / "+boxes.Count;
            foreach(var id in draft.Modules.Concat(draft.CurrentLayout.Order.Except(draft.Modules)))
            {
                var b=boxes[id];
                int index=Array.IndexOf(draft.Modules,id);
                b.IsChecked=index>=0;
                if((categories.SelectedIndex>0 && Category(id)!=categories.SelectedIndex) ||
                   !(NameOf(id)+" "+id).Contains(query.Text.Trim(),StringComparison.OrdinalIgnoreCase)) continue;
                var row=Columns(22,-1,28,28);
                row.Margin=new(0,1,0,1);
                var handle=IconText(Glyph(id),14,"Muted");
                Add(row,handle,0);
                Add(row,b,1);
                if(index>=0)
                {
                    var up=Tool("\uE70E",T("Вверх","Up")+" · "+NameOf(id),()=>Move(id,draft.Modules[index-1]));
                    var down=Tool("\uE70D",T("Вниз","Down")+" · "+NameOf(id),()=>Move(id,draft.Modules[index+1]));
                    up.IsEnabled=index>0;
                    down.IsEnabled=index<draft.Modules.Length-1;
                    Add(row,up,2);Add(row,down,3);
                    handle.Cursor=Cursors.SizeAll;
                    handle.ToolTip=T("Перетащите для сортировки","Drag to reorder");
                    handle.MouseMove+=(_,e)=>{
                        if(e.LeftButton==MouseButtonState.Pressed)
                        {
                            dragging=id;
                            try { DragDrop.DoDragDrop(handle,new DataObject("Widget.Module",id),DragDropEffects.Move); }
                            finally { dragging=null; }
                        }
                    };
                    row.AllowDrop=true;
                    row.DragOver+=(_,e)=>{e.Effects=dragging!=null?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;};
                    row.Drop+=(_,e)=>{if(dragging is string source) Move(source,id);e.Handled=true;};
                }
                rows.Children.Add(row);
            }
        }

        void Reload()
        {
            changing=true;
            picker.Items.Clear();
            foreach(var item in draft.Layouts)
                picker.Items.Add(new ComboBoxItem{Content=LayoutName(item),Tag=item.Id});
            picker.SelectedIndex=draft.Layouts.IndexOf(draft.CurrentLayout);
            changing=false;
            name.Text="";
            name.ToolTip=T("Новое имя профиля","New profile name");
            note.Text="";
            Render();
        }
        picker.SelectionChanged+=(_,_)=>{
            if(changing || picker.SelectedItem is not ComboBoxItem item) return;
            draft.ChooseLayout((string)item.Tag);
            Reload();
        };
        void Edit(bool create,bool copy)
        {
            if(draft.NameLayout(name.Text,create,copy)) Reload();
            else { note.Text=T("Нужно уникальное имя. Основной защищён. Максимум 32 профиля.","Use a unique name. Default is protected. Limit 32.");name.Focus(); }
        }
        tools.Children.Add(Chip(T("Создать","New"),()=>Edit(true,false)));
        tools.Children.Add(Chip(T("Копия","Copy"),()=>Edit(true,true)));
        tools.Children.Add(Chip(T("Переименовать","Rename"),()=>Edit(false,false)));
        tools.Children.Add(Chip(T("Удалить","Delete"),()=>{
            if(draft.LayoutId!="default" && ConfirmBuild(T("Удалить профиль «","Delete profile “")+draft.CurrentLayout.Name+T("»?","”?")))
            {draft.DeleteLayout();Reload();}
        }));
        query.TextChanged+=(_,_)=>Render();
        categories.SelectionChanged+=(_,_)=>Render();
        Reload();
        return panel;
    }
}
