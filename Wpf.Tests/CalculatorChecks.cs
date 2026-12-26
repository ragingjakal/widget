using static DesktopWidget.Checks;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task TestCalculator()
    {
        Assert(Arithmetic.Evaluate("2+4×5")==22,"precedence");
        Assert(Arithmetic.Evaluate("-(3,5-2)*2")==-3,"sign and decimal");
        Assert(Arithmetic.Evaluate("100+10%")==100.1m,"mathematical percent");
        Assert(Arithmetic.Evaluate(" 2 + 3 / .5 ")==8,"spaces");
        foreach(var bad in new[]{"1/0","1 2","(3","1..2","1.2,3","System.IO","1e3",new string('9',40), new string('(',40)+"1",new string('0',193)})
        {
            try{Arithmetic.Evaluate(bad);throw new Exception("accepted "+bad);}
            catch(Exception e) when(e is ArithmeticException or FormatException){Assert(true,"rejected");}
        }
        Assert(Arithmetic.ConvertUnit("volume","m³","mm³",1)==1000000000,"volume");
        Assert(Arithmetic.ConvertUnit("volume","cm³","ml",1)==1,"ml");
        Assert(Arithmetic.ConvertUnit("area","km²","mm²",1)==1000000000000,"area");
        Assert(Arithmetic.ConvertUnit("temperature","°F","K",32)==273.15m,"temperature");
        Assert(Arithmetic.ConvertUnit("speed","km/h","m/s",36)==10,"speed");
        Assert(Arithmetic.ConvertUnit("length","ft","cm",1)==30.48m,"length");
        Assert(Arithmetic.ConvertUnit("mass","kg","mg",1)==1000000,"mass");
        Pref.Modules=["calculator"];
        active="calculator";
        foreach(int width in new[]{280,420,900})
        {
            Width=width;Height=width==280?260:500;
            convertMode=false;
            RenderShell();
            ShowPage();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            void Click(string key)=>All<Button>(current!).First(b=>b.Content as string==key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach(string key in new[]{"AC","1",",","5","×","2","="}) Click(key);
            Assert(calcInput=="3","button arithmetic");
            Click("÷"); Click("0"); Click("=");
            Assert(All<TextBlock>(current!).Any(t=>t.Text=="Деление на ноль"),"zero error");
            Click("Единицы");
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert(All<ComboBox>(current!).Count()==3 && All<TextBox>(current!).Last().Text=="0,1","converter");
        }
    }
}
