using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    static readonly Dictionary<string,string[]> Palettes = new()
    {
        ["dark"] = ["#141414","#202020","#2B2B2B","#383838","#414141","#F5F5F5","#B9B9B9"],
        ["light"] = ["#F3F3F3","#FFFFFF","#F4F4F4","#DEDEDE","#E4E4E4","#1D1D1D","#585858"],
        ["navy"] = ["#0C1422","#142236","#1E3049","#314766","#3C5270","#F3F7FF","#B5C9E0"],
        ["amoled"] = ["#000000","#080808","#151515","#2B2B2B","#333333","#FFFFFF","#B8B8B8"],
        ["glass"] = ["#17212D","#A5233042","#B43A495E","#5CDBE9FF","#654F6682","#FFFFFF","#D4E1F2"]
    };
    static Color Tint(string value) => (Color)ColorConverter.ConvertFromString(value);
    static LinearGradientBrush Shine(string a,string b) => new(Tint(a),Tint(b),55);

    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);

    void Backdrop()
    {
        bool glass = Pref.Theme == "glass";
        bool blurred = false;
        if (source != null && OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {
            int material = glass ? 3 : 1;
            int night = Pref.Theme == "light" ? 0 : 1;
            DwmSetWindowAttribute(source.Handle,20,ref night,4);
            var margins = new Margins { Left = glass ? -1 : 0 };
            int result = DwmSetWindowAttribute(source.Handle,38,ref material,4);
            blurred = DwmExtendFrameIntoClientArea(source.Handle,ref margins) == 0 && result == 0 && glass;
            if (source.CompositionTarget != null)
                source.CompositionTarget.BackgroundColor = blurred ? Colors.Transparent : Tint(Palettes[Pref.Theme][0]);
        }
        Background = !glass ? B("Back") : blurred ? Shine("#B52C3948","#D5101724") : Shine("#39485B","#101724");
        panel.Background = glass ? Shine("#B54C5D73","#BA162232") : B("Card");
        panel.BorderBrush = glass ? Shine("#ACFFFFFF","#224D7695") : B("Line");
        snow.Light = Pref.Theme == "light";
        snow.Enabled = Pref.Snow;
    }

    FrameworkElement ThemePicker(Preferences draft)
    {
        string Label(string key) => key switch
        {
            "dark" => T("Тёмная","Dark"), "light" => T("Светлая","Light"),
            "navy" => T("Тёмно-синяя","Midnight blue"), "amoled" => T("AMOLED-чёрная","AMOLED black"),
            _ => "Liquid Glass"
        };
        Grid Sample(string key, string glyph)
        {
            var row = Columns(40,-1,20);
            var swatches = Columns(-1,-1,-1);
            foreach (int i in new[]{0,2,5})
                Add(swatches,new Border { Background = new SolidColorBrush(Tint(Palettes[key][i])),
                    CornerRadius = new(3), Height = 14, Margin = new(1,0,1,0) },swatches.Children.Count);
            Add(row,swatches,0);
            var name = Text(Label(key),12);
            name.Margin = new(7,0,0,0);
            Add(row,name,1);
            Add(row,IconText(glyph,11),2);
            return row;
        }
        var picker = ActionButton(Sample(draft.Theme,"\uE70D"),tip:T("Выбрать тему","Choose theme"));
        picker.Background = B("Field");
        picker.Height = 30;
        picker.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var options = new StackPanel();
        var menu = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = picker, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false, AllowsTransparency = true,
            Child = new Border { Child = options, Padding = new(4), CornerRadius = new(9),
                Background = B("Back"), BorderBrush = B("Line"), BorderThickness = new(1) }
        };
        foreach (var key in Palettes.Keys)
        {
            var item = ActionButton(Sample(key,key == draft.Theme ? "\uE73E" : ""),() =>
            {
                menu.IsOpen = false;
                draft.Theme = key;
                picker.Content = Sample(key,"\uE70D");
                for (int i=0;i<options.Children.Count;i++)
                {
                    var id = Palettes.Keys.ElementAt(i);
                    ((Button)options.Children[i]).Content = Sample(id,id == key ? "\uE73E" : "");
                }
            },Label(key));
            item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            item.Height = 28;
            options.Children.Add(item);
        }
        picker.Click += (_,_) => { menu.Child.SetValue(WidthProperty,picker.ActualWidth); menu.IsOpen = true; };
        picker.Unloaded += (_,_) => menu.IsOpen = false;
        return picker;
    }

    readonly SnowLayer snow = new();
    sealed class SnowLayer : FrameworkElement
    {
        readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        readonly System.Diagnostics.Stopwatch time = new();
        bool enabled;
        public bool Light;
        public bool Enabled { set { enabled = value; Update(); } }
        public SnowLayer()
        {
            ClipToBounds = true;
            IsHitTestVisible = false;
            IsVisibleChanged += (_,_) => Update();
            timer.Tick += (_,_) => InvalidateVisual();
        }
        void Update()
        {
            if (enabled && IsVisible && SystemParameters.ClientAreaAnimation) { time.Start(); timer.Start(); }
            else { timer.Stop(); time.Stop(); }
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            if (!timer.IsEnabled) return;
            double seconds = time.Elapsed.TotalSeconds;
            int count = Math.Clamp((int)(ActualWidth * ActualHeight / 8200),10,44);
            dc.PushOpacity(.42);
            for (int i=0;i<count;i++)
            {
                double x = (i*.618034 % 1)*ActualWidth + Math.Sin(i + seconds*.65)*8;
                double y = ((i*.38197 % 1)*ActualHeight + seconds*(12+i%13)) % (ActualHeight+6) - 3;
                double radius = .75 + (i%4)*.35;
                dc.DrawEllipse(Light ? Brushes.SlateGray : Brushes.White,null,new Point(x,y),radius,radius);
            }
            dc.Pop();
        }
    }
}
