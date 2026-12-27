using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task TestJsonEditor()
    {
        const string input="""{"ю":"a \" x,{}\\","ю":1234567890123456789012345678901234567890,"x":[-0.00e+42,null,false,true,{},[],"\u0041"]}""";
        var pretty=JsonLayout.Format(input,true);
        Assert(pretty.Contains('\n') && JsonLayout.Format(pretty,false)==input,"lexemes");
        Assert(pretty==JsonLayout.Format(pretty,true),"idempotent");
        var deep=new string('[',64)+new string(']',64);
        Assert(JsonLayout.Format(deep,null)==deep,"depth 64");
        var full="\""+new string('ю',JsonLayout.Limit/2-1)+"\"";
        Assert(JsonLayout.Format(full,false)==full,"exact UTF-8 limit");
        foreach(var oversized in new[]{" "+full,"["+full.Remove(1,1)+"]"})
        {
            try {JsonLayout.Format(oversized,true);throw new Exception("accepted oversized UTF-8");}
            catch(InvalidDataException){Assert(true,"input or expanded UTF-8 limit");}
        }
        foreach(var bad in new[]{"","[1,]","{}{}","01",new string('[',65)+new string(']',65),new string(' ',JsonLayout.Limit+1)})
        {
            try {JsonLayout.Format(bad,null);throw new Exception("accepted");}
            catch(Exception e) when(e is JsonException or InvalidDataException){Assert(true,"rejected");}
        }
        Pref.Modules=["json","notes"];
        active="json";
        Width=280;Height=260;
        RenderShell();ShowPage();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var box=All<TextBox>(current!).Single();
        async Task ClickJson(string label)
        {
            All<Button>(current!).Single(b=>b.Content as string==label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<50 && box.IsReadOnly;i++) await Task.Delay(20);
            Assert(!box.IsReadOnly,"editor unlocked");
        }
        bool PasteCancelled(string value)
        {
            var args=new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText,value),false,DataFormats.UnicodeText);
            box.RaiseEvent(args);
            return args.CommandCancelled;
        }
        box.Text="[]";
        Assert(PasteCancelled(full),"paste exceeding UTF-8 limit");
        box.SelectAll();
        Assert(!PasteCancelled(full),"paste replacing selection");
        box.Text="{\r\n\"😀ю\": ?}";
        var invalid=box.Text;
        await ClickJson("Проверить");
        Assert(box.Text==invalid && All<TextBlock>(current!).Any(t=>t.Text=="Ошибка JSON · строка 2, байт 11 (UTF-8)"),"UTF-8 error position");
        box.Text="  [ \"😀 ю\", \"\\uD83D\\uDE00\" ]  ";
        var original=box.Text;
        await ClickJson("Проверить");
        Assert(box.Text==original && All<TextBlock>(current!).Any(t=>t.Text=="JSON корректен"),"validation preserves whitespace");
        await ClickJson("Сжать");
        Assert(box.Text=="[\"😀 ю\",\"\\uD83D\\uDE00\"]","compact Unicode");
        box.Text=input;
        All<Button>(current!).First(b=>b.Content as string=="Отступы").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<50 && box.IsReadOnly;i++) await Task.Delay(20);
        Assert(box.Text.Replace("\r\n","\n")==pretty,"format button");
        SelectTab("notes");
        SelectTab("json");
        UpdateLayout();
        Assert(All<TextBox>(current!).Single().Text.Contains("1234567890"),"draft");
    }
}
