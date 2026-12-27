using System.Globalization;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using Side=System.Windows.Controls.Dock;

namespace DesktopWidget;

internal sealed class Arithmetic
{
    readonly string input;
    int pos;
    Arithmetic(string expression)
    {
        if(expression.Length>192) throw new FormatException();
        input=expression.Replace(',','.').Replace('×','*').Replace('÷','/').Replace('−','-');
    }
    char Current => pos<input.Length ? input[pos] : '\0';
    bool Eat(char c)
    {
        while(char.IsWhiteSpace(Current)) pos++;
        if(Current!=c) return false;
        pos++;
        return true;
    }
    decimal Sum(int depth)
    {
        var n=Product(depth);
        while(true)
        {
            if(Eat('+')) n+=Product(depth);
            else if(Eat('-')) n-=Product(depth);
            else return n;
        }
    }
    decimal Product(int depth)
    {
        var n=Factor(depth);
        while(true)
        {
            if(Eat('*')) n*=Factor(depth);
            else if(Eat('/')) n/=Factor(depth);
            else return n;
        }
    }
    decimal Factor(int depth)
    {
        if(depth>32) throw new FormatException();
        if(Eat('-')) return -Factor(depth+1);
        if(Eat('+')) return Factor(depth+1);
        decimal value;
        if(Eat('('))
        {
            value=Sum(depth+1);
            if(!Eat(')')) throw new FormatException();
        }
        else
        {
            int start=pos;
            while(char.IsAsciiDigit(Current)||Current=='.') pos++;
            value=decimal.Parse(input[start..pos],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
        }
        return Eat('%') ? value/100m : value;
    }
    internal static decimal Evaluate(string expression)
    {
        var parser=new Arithmetic(expression);
        decimal result=parser.Sum(0);
        if(parser.pos!=parser.input.Length) throw new FormatException();
        return result;
    }

}

internal sealed partial class MainWindow
{
    string calcInput="";
    string DisplayNumber(decimal value)=>value.ToString("0.############################",
        CultureInfo.GetCultureInfo(T("ru-RU","en-US")));

    FrameworkElement CalculatorView()
    {
        var root=new DockPanel{MaxWidth=500};
        var display=new TextBox{Text=calcInput,FontSize=21,TextAlignment=TextAlignment.Right,
            MaxLength=192,Height=35,VerticalContentAlignment=VerticalAlignment.Center,Margin=new(0,4,0,3)};
        var note=Text("",11,"Muted");
        var line=Columns(-1,34);
        Add(line,display,0);
        Dock(root,line,Side.Top);
        Dock(root,note,Side.Bottom);
        var pad=new UniformGrid{Rows=4,Columns=5,MaxWidth=500,MaxHeight=350,MinHeight=108};
        bool evaluated=false;
        display.TextChanged+=(_,_)=>{calcInput=display.Text;note.Text="";evaluated=false;};
        void Enter(string key)
        {
            if(key=="=")
            {
                try
                {
                    display.Text=DisplayNumber(Arithmetic.Evaluate(display.Text));
                    evaluated=true;
                }
                catch(DivideByZeroException){note.Text=T("Деление на ноль","Division by zero");}
                catch(OverflowException){note.Text=T("Слишком большое число","Overflow");}
                catch(FormatException){note.Text=T("Проверьте выражение","Invalid expression");}
                display.CaretIndex=display.Text.Length;
            }
            else if(key=="AC"){display.Clear();}
            else if(key=="⌫")
            {
                if(display.SelectionLength==0 && display.CaretIndex>0)
                    display.Select(display.CaretIndex-1,1);
                display.SelectedText="";
            }
            else
            {
                if(evaluated && (char.IsDigit(key[0]) || key=="(")) display.SelectAll();
                if(display.Text.Length-display.SelectionLength+key.Length>192) return;
                int at=display.SelectionStart;
                display.SelectedText=key;
                display.CaretIndex=at+key.Length;
            }
            display.Focus();
        }
        Add(line,ActionButton("⌫",()=>Enter("⌫"),T("Удалить символ","Backspace")),1);
        display.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){Enter("=");e.Handled=true;}};
        display.PreviewTextInput+=(_,e)=>{if(e.Text=="="){Enter("=");e.Handled=true;} else if(evaluated && e.Text.Length>0 && (char.IsDigit(e.Text[0]) || e.Text=="(")) display.SelectAll();};
        foreach(string key in new[]{"7","8","9","÷","AC","4","5","6","×","(","1","2","3","−",")","0",T(",","."),"%","+","="})
        {
            bool op="×÷−+=".Contains(key);
            var button=ActionButton(key,()=>Enter(key));
            button.Background=op ? new SolidColorBrush(Color.FromRgb(255,176,68)) : B(char.IsDigit(key[0])?"Field":"Hover");
            if(op) button.Foreground=Brushes.Black;
            button.Padding=new(0);
            button.MinHeight=0;
            button.Height=double.NaN;
            button.Margin=new(2);
            button.SizeChanged+=(_,_)=>{
                var size=Math.Min(button.ActualWidth,button.ActualHeight);
                button.FontSize=Math.Clamp(size*.44,11,26);
                if(VisualTreeHelper.GetChildrenCount(button)>0 && VisualTreeHelper.GetChild(button,0) is Border edge) edge.CornerRadius=new(Math.Min(7,size*.16));
            };
            button.Click+=(_,_)=>{
                if(SystemParameters.ClientAreaAnimation) button.BeginAnimation(OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(110)));
            };
            pad.Children.Add(button);
        }
        var viewport=Scroll(pad);
        viewport.SizeChanged+=(_,_)=>pad.Height=Math.Clamp(viewport.ActualHeight,108,350);
        root.Children.Add(viewport);
        root.Loaded+=(_,_)=>{if(!viewOnly && current==root && IsActive){display.Focus();display.CaretIndex=display.Text.Length;}};
        return root;
    }

}
