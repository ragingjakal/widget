using System.Globalization;
using System.Windows.Automation;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    readonly string[] numbers = ["","10","1"];
    bool subtract = true;

    static (decimal delta, decimal total, decimal share)? Split(string[] fields, bool discount)
    {
        static bool Read(string value, out decimal amount) => decimal.TryParse(
            value.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out amount);
        if (!Read(fields[0],out var amount) || amount > 1_000_000_000_000m ||
            !Read(fields[1],out var percent) || percent > (discount ? 100 : 1000) ||
            !int.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out int people) ||
            people < 1 || people > 999) return null;
        var delta = decimal.Round(amount*percent/100,2,MidpointRounding.AwayFromZero);
        var total = decimal.Round(amount + (discount ? -delta : delta),2,MidpointRounding.AwayFromZero);
        return (delta,total,decimal.Round(total/people,2,MidpointRounding.AwayFromZero));
    }

    FrameworkElement QuickMathView()
    {
        var box = new StackPanel();
        var mode = Columns(-1,-1);
        var minus = ActionButton(T("Скидка","Discount"));
        var plus = ActionButton(T("Чаевые","Tip"));
        Add(mode,minus,0);
        Add(mode,plus,1);
        box.Children.Add(Card(mode,"Back",2));
        var input = Columns(-2,-1,-1);
        input.Margin = new(0,4,0,4);
        box.Children.Add(input);
        string[] names = [T("Сумма","Amount"),"%",T("Человек","People")];
        var total = Text("",17,bold:true);
        var detail = Text("",11,"Muted");
        var fields = new TextBox[3];
        for (int i=0;i<3;i++)
        {
            int index = i;
            var group = new StackPanel { Margin = new(2,0,2,0) };
            group.Children.Add(Text(names[i],10.5,"Muted"));
            var field = fields[i] = new TextBox { Text = numbers[i], Height = 27, MaxLength = 16 };
            AutomationProperties.SetName(field,names[i]);
            field.GotKeyboardFocus += (_,_) => field.SelectAll();
            field.TextChanged += (_,_) => { numbers[index] = field.Text; Calculate(); };
            group.Children.Add(field);
            Add(input,group,i);
        }
        var result = new StackPanel();
        detail.TextWrapping = TextWrapping.Wrap;
        result.Children.Add(total);
        result.Children.Add(detail);
        box.Children.Add(Card(result));
        var reset = ActionButton(T("Сброс","Reset"),() =>
        {
            fields[0].Clear();
            fields[1].Text = "10";
            fields[2].Text = "1";
            fields[0].Focus();
        });
        box.Children.Add(reset);
        void Calculate()
        {
            minus.Background = subtract ? B("Hover") : Brushes.Transparent;
            plus.Background = !subtract ? B("Hover") : Brushes.Transparent;
            if (Split(numbers,subtract) is not { } value)
            {
                total.Text = numbers[0].Length == 0 ? T("Введите сумму","Enter amount") : T("Проверьте ввод","Check input");
                detail.Text = (subtract ? "0–100%" : "0–1000%") + T(" · 1–999 человек"," · 1–999 people");
                return;
            }
            total.Text = T("Итого ","Total ") + value.total.ToString("0.00");
            total.ToolTip = total.Text;
            detail.Text = (subtract ? "−" : "+") + value.delta.ToString("0.00") +
                T("  ·  На каждого ≈ ","  ·  Each ≈ ") + value.share.ToString("0.00");
        }
        minus.Click += (_,_) => { subtract = true; Calculate(); };
        plus.Click += (_,_) => { subtract = false; Calculate(); };
        Calculate();
        return Scroll(box);
    }
}
