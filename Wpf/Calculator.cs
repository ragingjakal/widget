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
    internal static readonly Dictionary<string,Dictionary<string,decimal>> Units = new()
    {
        ["length"]=new(){{"mm",.001m},{"cm",.01m},{"dm",.1m},{"m",1},{"km",1000},{"in",.0254m},{"ft",.3048m}},
        ["area"]=new(){{"mm²",.000001m},{"cm²",.0001m},{"dm²",.01m},{"m²",1},{"km²",1000000},{"ha",10000}},
        ["volume"]=new(){{"mm³",.000000001m},{"cm³",.000001m},{"dm³",.001m},{"m³",1},{"ml",.000001m},{"l",.001m}},
        ["mass"]=new(){{"mg",.000001m},{"g",.001m},{"kg",1},{"t",1000},{"lb",.45359237m}},
        ["temperature"]=new(){{"°C",1},{"°F",1},{"K",1}},
        ["speed"]=new(){{"m/s",3.6m},{"km/h",1},{"mph",1.609344m}}
    };
    internal static decimal ConvertUnit(string category,string from,string to,decimal number)
    {
        var units=Units[category];
        var a=units[from];
        var b=units[to];
        if(category!="temperature") return from==to ? number : number*a/b;
        var c=from switch{"K"=>number-273.15m,"°F"=>(number-32m)*5m/9m,_=>number};
        if(c< -273.15m) throw new ArithmeticException();
        return to switch{"K"=>c+273.15m,"°F"=>c*9m/5m+32m,_=>c};
    }
}

internal sealed partial class MainWindow
{
    string calcInput="";
    bool convertMode;
    string DisplayNumber(decimal value)=>value.ToString("0.############################",
        CultureInfo.GetCultureInfo(T("ru-RU","en-US")));

    FrameworkElement CalculatorView()
    {
        var root=new DockPanel{MaxWidth=500};
        var toggle=Columns(-1,-1.45);
        void Mode(bool convert){convertMode=convert;ShowPage();}
        Add(toggle,ActionButton(NameOf("calculator"),()=>Mode(false),primary:!convertMode),0);
        Add(toggle,ActionButton(T("Единицы","Unit converter"),()=>Mode(true),primary:convertMode),1);
        Dock(root,toggle,Side.Top);
        if(convertMode){root.Children.Add(Converter());return root;}
        var display=new TextBox{Text=calcInput,FontSize=21,TextAlignment=TextAlignment.Right,
            MaxLength=192,Height=35,VerticalContentAlignment=VerticalAlignment.Center,Margin=new(0,4,0,3)};
        var note=Text(T("Процент делит на 100","Percent divides by 100"),11,"Muted");
        var line=Columns(-1,34);
        Add(line,display,0);
        Dock(root,line,Side.Top);
        Dock(root,note,Side.Bottom);
        var pad=new UniformGrid{Rows=4,Columns=5,MaxWidth=350,MaxHeight=280,MinHeight=108};
        bool evaluated=false;
        display.TextChanged+=(_,_)=>{calcInput=display.Text;note.Text=T("Процент делит на 100","Percent divides by 100");evaluated=false;};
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
        display.PreviewTextInput+=(_,e)=>{if(e.Text=="="){Enter("=");e.Handled=true;}};
        foreach(string key in new[]{"7","8","9","÷","AC","4","5","6","×","(","1","2","3","−",")","0",T(",","."),"%","+","="})
        {
            bool op="×÷−+=".Contains(key);
            var button=ActionButton(key,()=>Enter(key));
            button.Background=op ? new SolidColorBrush(Color.FromRgb(255,176,68)) : B(char.IsDigit(key[0])?"Field":"Hover");
            if(op) button.Foreground=Brushes.Black;
            button.Padding=new(0);
            button.MinHeight=0;
            button.Margin=new(1);
            button.SizeChanged+=(_,_)=>{
                var size=Math.Min(button.ActualWidth,button.ActualHeight);
                button.FontSize=Math.Clamp(size*.44,11,26);
                if(VisualTreeHelper.GetChildrenCount(button)>0 && VisualTreeHelper.GetChild(button,0) is Border edge) edge.CornerRadius=new(size/2);
            };
            button.Click+=(_,_)=>{
                if(SystemParameters.ClientAreaAnimation) button.BeginAnimation(OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(110)));
            };
            pad.Children.Add(button);
        }
        pad.SizeChanged+=(_,_)=>{
            var diameter=Math.Max(24,Math.Min(pad.ActualWidth/5,pad.ActualHeight/4)-2);
            foreach(Button button in pad.Children) button.Width=button.Height=diameter;
        };
        var viewport=Scroll(pad);
        viewport.SizeChanged+=(_,_)=>pad.Height=Math.Clamp(viewport.ActualHeight,108,280);
        root.Children.Add(viewport);
        root.Loaded+=(_,_)=>{if(!viewOnly && current==root && IsActive){display.Focus();display.CaretIndex=display.Text.Length;}};
        return root;
    }

    FrameworkElement Converter()
    {
        var panel=new StackPanel{Margin=new(0,5,0,0)};
        var categories=new ComboBox{Height=28,ItemsSource=Pref.Lang=="ru" ?
            new[]{"Длина","Площадь","Объём","Масса","Температура","Скорость"} :
            new[]{"Length","Area","Volume","Mass","Temperature","Speed"}};
        panel.Children.Add(categories);
        var input=new TextBox{Text="1",MaxLength=80,Height=30};
        System.Windows.Automation.AutomationProperties.SetName(input,T("Значение","Value"));
        var result=new TextBox{IsReadOnly=true,Height=30};
        var from=new ComboBox{Height=30};
        var to=new ComboBox{Height=30};
        var warning=Paragraph("","Warning",11);
        void Row(TextBox value,ComboBox units)
        {
            var row=Columns(-1,80);
            row.Margin=new(0,4,0,4);
            Add(row,value,0);Add(row,units,1);panel.Children.Add(row);
        }
        Row(input,from);
        panel.Children.Add(ActionButton(T("⇅ Поменять местами","⇅ Swap units"),()=>{
            int old=from.SelectedIndex;from.SelectedIndex=to.SelectedIndex;to.SelectedIndex=old;
        }));
        Row(result,to);
        panel.Children.Add(warning);
        string category="";
        void Update()
        {
            result.Text=warning.Text="";
            if(from.SelectedItem is not string source || to.SelectedItem is not string target) return;
            try
            {
                var value=decimal.Parse(input.Text.Trim().Replace(',','.'),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
                result.Text=DisplayNumber(Arithmetic.ConvertUnit(category,source,target,value));
            }
            catch(Exception e) when(e is FormatException or ArithmeticException)
            {warning.Text=T("Проверьте число и диапазон","Check number and range");}
        }
        categories.SelectionChanged+=(_,_)=>{
            category=Arithmetic.Units.Keys.ElementAt(categories.SelectedIndex);
            from.ItemsSource=Arithmetic.Units[category].Keys.ToArray();
            to.ItemsSource=Arithmetic.Units[category].Keys.ToArray();
            from.SelectedIndex=0;
            to.SelectedIndex=1;
        };
        from.SelectionChanged+=(_,_)=>Update();
        to.SelectionChanged+=(_,_)=>Update();
        input.TextChanged+=(_,_)=>Update();
        categories.SelectedIndex=0;
        return Scroll(panel);
    }
}
