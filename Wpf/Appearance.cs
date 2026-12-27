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
        ["glass"] = ["#171717","#00000000","#20000000","#63FFFFFF","#42FFFFFF","#FFFFFF","#FAFAFA"]
    };
    static Color Tint(string value) => (Color)ColorConverter.ConvertFromString(value);
    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    struct Accent { public int State, Flags; public uint Color; public int Animation; }
    [StructLayout(LayoutKind.Sequential)]
    struct CompositionData { public int Attribute; public IntPtr Data; public nuint Size; }
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);

    bool accentActive, clearGlass;
    bool AccentBlur(bool enable)
    {
        if (source == null || !OperatingSystem.IsWindowsVersionAtLeast(10,0,17134)) return false;
        // WCA_ACCENT_POLICY. Нейтральная тонировка применяется только к подложке.
        var accent = new Accent { State = enable ? 3 : 0, Color = 0 };
        int size = Marshal.SizeOf<Accent>();
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent,memory,false);
            var data = new CompositionData { Attribute = 19, Data = memory, Size = (nuint)size };
            return SetWindowCompositionAttribute(source.Handle,ref data);
        }
        catch (EntryPointNotFoundException) { return false; }
        finally { Marshal.FreeHGlobal(memory); }
    }

    static bool TransparentEffects()
    {
        if (SystemParameters.HighContrast) return false;
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency",1) is not 0;
        }
        catch (Exception) { return false; }
    }

    readonly Border glassOutline = new()
    {
        IsHitTestVisible = false, CornerRadius = new(8), BorderThickness = new(1),
        Visibility = Visibility.Collapsed
    };

    void Backdrop()
    {
        bool glass = Appearance.Theme == "glass";
        bool supported = source != null && OperatingSystem.IsWindowsVersionAtLeast(10,0,22621);
        if (accentActive) { AccentBlur(false); accentActive = false; }
        clearGlass = false;
        if (source != null)
        {
            bool enabled = glass && TransparentEffects();
            if (supported)
            {
                int none = 1, night = Appearance.Theme == "light" ? 0 : 1;
                DwmSetWindowAttribute(source.Handle,20,ref night,4);
                DwmSetWindowAttribute(source.Handle,38,ref none,4);
            }
            if (enabled) clearGlass = accentActive = AccentBlur(true);
            if (enabled && !clearGlass && supported)
            {
                int acrylic = 3;
                clearGlass = DwmSetWindowAttribute(source.Handle,38,ref acrylic,4) == 0;
            }
            if (supported || glass)
            {
                var margins = new Margins { Left = clearGlass ? -1 : 0 };
                DwmExtendFrameIntoClientArea(source.Handle,ref margins);
            }
            if (source.CompositionTarget != null)
                source.CompositionTarget.BackgroundColor = clearGlass ? Colors.Transparent : Tint(Palettes[Appearance.Theme][0]);
        }
        if (glass && !clearGlass)
        {
            // Светлая матовая подложка для систем без размытия.
            string[] keys = ["Back","Card","Field","Line","Hover","Ink","Muted","Gain","Loss","Warning"];
            string[] colors = ["#F5F5F5","#00000000","#40FFFFFF","#70FFFFFF","#BFFFFFFF","#151515","#323232","#145335","#912B2B","#804000"];
            for (int i=0;i<keys.Length;i++) SetColor(keys[i],Tint(colors[i]));
        }
        // Одна равномерная подложка на всё окно. Контур не участвует в компоновке.
        Background = glass ? new SolidColorBrush(Tint(clearGlass ? "#98000000" : "#E8E8E8")) : B("Back");
        Foreground = B("Ink");
        panel.Background = glass ? Brushes.Transparent : B("Card");
        panel.BorderBrush = glass ? Brushes.Transparent : B("Line");
        glassOutline.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        glassOutline.BorderBrush = new SolidColorBrush(Tint(clearGlass ? "#35FFFFFF" : "#18000000"));
        snow.Light = Appearance.Theme == "light" || (glass && !clearGlass);
        snow.Level = Appearance.SnowHeight;
        snow.Blizzard = Appearance.Blizzard;
        SetHoliday(Appearance.Snow);
    }

    void SetHoliday(bool enabled)
    {
        header.Margin=enabled ? new Thickness(0,18,0,0) : default;
        snow.Enabled=enabled;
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
                Theme();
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
}
