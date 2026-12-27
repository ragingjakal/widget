using System.IO;
using System.Text;
using System.Text.Json;
using Side=System.Windows.Controls.Dock;

namespace DesktopWidget;

internal static class JsonLayout
{
    internal const int Limit=1024*1024;
    internal static string Format(string source,bool? pretty)
    {
        if(source.Length>Limit || new UTF8Encoding(false,true).GetByteCount(source)>Limit)
            throw new InvalidDataException();
        using var document=JsonDocument.Parse(source,new JsonDocumentOptions { MaxDepth=64 });
        if(pretty==null) return source;
        // Only change whitespace outside strings. Preserve duplicates and number lexemes.
        var result=new StringBuilder(source.Length);
        int level=0;
        bool quoted=false;
        char previous='\0';
        void Line()
        {
            if(pretty==true) result.Append('\n').Append(' ',level*2);
        }
        for(int i=0;i<source.Length;i++)
        {
            char c=source[i];
            if(quoted)
            {
                result.Append(c);
                if(c=='\\') result.Append(source[++i]);
                else if(c=='"') quoted=false;
                continue;
            }
            if(char.IsWhiteSpace(c)) continue;
            if(c is ']' or '}')
            {
                level--;
                if(previous is not ('[' or '{')) Line();
            }
            else if(previous is '[' or '{' or ',') Line();
            else if(previous==':' && pretty==true) result.Append(' ');
            if(c is '[' or '{') level++;
            if(c=='"') quoted=true;
            previous=c;
            result.Append(c);
            if(result.Length>Limit) throw new InvalidDataException();
        }
        if(Encoding.UTF8.GetByteCount(result.ToString())>Limit) throw new InvalidDataException();
        return result.ToString();
    }
}

internal sealed partial class MainWindow
{
    string jsonDraft="";
    FrameworkElement JsonEditor()
    {
        var root=new DockPanel();
        var tools=new WrapPanel();
        var editor=new TextBox {Text=jsonDraft,AcceptsReturn=true,AcceptsTab=false,
            FontFamily=new FontFamily("Consolas"),FontSize=13,Padding=new(6),UndoLimit=12,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var message=Paragraph(T("Локально · до 1 МиБ · глубина 64","Local · 1 MiB · depth 64"),"Muted",11);
        editor.TextChanged+=(_,_)=>{jsonDraft=editor.Text;message.Text="";};
        DataObject.AddPastingHandler(editor,(_,e)=>{
            if(e.DataObject.GetData(DataFormats.UnicodeText) is not string value ||
               value.Length>JsonLayout.Limit ||
               Encoding.UTF8.GetByteCount(editor.Text)-Encoding.UTF8.GetByteCount(editor.SelectedText)
                   +Encoding.UTF8.GetByteCount(value)>JsonLayout.Limit)
            { e.CancelCommand();message.Text=T("Лимит 1 МиБ","1 MiB limit"); }
        });
        async void Run(bool? pretty)
        {
            string snapshot=editor.Text;
            tools.IsEnabled=false;
            editor.IsReadOnly=true;
            try
            {
                var value=await Task.Run(()=>JsonLayout.Format(snapshot,pretty));
                if(current!=root) return;
                if(pretty!=null) editor.Text=value;
                message.Text=T("JSON корректен","Valid JSON");
            }
            catch(JsonException error)
            {
                message.Text=T("Ошибка JSON · строка ","JSON error · line ")+(error.LineNumber+1)+
                    T(", байт ",", byte ")+(error.BytePositionInLine+1)+" (UTF-8)";
            }
            catch(Exception e) when(e is InvalidDataException or EncoderFallbackException)
            { message.Text=T("Проверьте Unicode и лимит 1 МиБ","Check Unicode and 1 MiB limit"); }
            finally{editor.IsReadOnly=false;tools.IsEnabled=true;}
        }
        tools.Children.Add(Chip(T("Проверить","Validate"),()=>Run(null)));
        tools.Children.Add(Chip(T("Отступы","Pretty"),()=>Run(true)));
        tools.Children.Add(Chip(T("Сжать","Compact"),()=>Run(false)));
        tools.Children.Add(Chip(T("Копировать","Copy"),()=>{
            try { Clipboard.SetText(editor.Text);message.Text=T("Скопировано","Copied"); }
            catch(System.Runtime.InteropServices.ExternalException){message.Text=T("Буфер занят","Clipboard busy");}
        }));
        Dock(root,tools,Side.Top);
        Dock(root,message,Side.Bottom);
        root.Children.Add(editor);
        return root;
    }
}
