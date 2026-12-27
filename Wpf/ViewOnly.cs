using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    const int ExStyle = -20, Layered = 0x80000, Transparent = 0x20, NoActivate = 0x08000000;
    const int PassiveStyles = Layered | Transparent | NoActivate;
    const uint NoRepeat = 0x4000;
    [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern nint GetStyle(nint hwnd,int index);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint hwnd,uint key,byte alpha,uint flags);
    [DllImport("user32.dll")] static extern nint SetActiveWindow(nint hwnd);

    bool viewOnly, changingViewStyle;
    int addedStyles, hotkeyId;
    string registeredKey = "";
    Forms.ToolStripMenuItem? viewItem;

    static bool ParseShortcut(string value,out uint mods,out uint key)
    {
        mods = key = 0;
        var parts = value.ToUpperInvariant().Split('+',StringSplitOptions.TrimEntries);
        foreach (var part in parts.SkipLast(1))
        {
            uint bit = part switch { "CTRL"=>2u, "ALT"=>1u, "SHIFT"=>4u, _=>0u };
            if (bit==0 || (mods & bit)!=0) return false;
            mods |= bit;
        }
        if (parts[^1] is [>= 'A' and <= 'Z' or >= '0' and <= '9']) key = parts[^1][0];
        else if (parts[^1].StartsWith('F') && int.TryParse(parts[^1].AsSpan(1),out int f) && f is >=1 and <=11)
            key = (uint)(111+f);
        return (mods & 3)!=0 && key!=0;
    }

    // Keep the previous binding reserved until the new profile is safely written.
    bool BindShortcut(string requested,Func<bool> commit,Action<string> warn)
    {
        if (requested.Equals(registeredKey,StringComparison.OrdinalIgnoreCase)) return commit();
        int next = 0;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (requested.Length>0)
        {
            if (!ParseShortcut(requested,out uint mods,out uint key))
            {
                warn(T("Нужны Ctrl или Alt и A–Z, 0–9 или F1–F11.","Use Ctrl or Alt with A–Z, 0–9 or F1–F11."));
                return false;
            }
            next = hotkeyId==101 ? 102 : 101;
            if (tray==null)
            {
                warn(T("Недоступен значок в трее","Tray icon unavailable"));
                return false;
            }
            if (!RegisterHotKey(hwnd,next,mods|NoRepeat,key))
            {
                var error = Marshal.GetLastWin32Error();
                warn((error==1409 ? T("Сочетание занято: ","Shortcut in use: ") :
                    T("Клавиша недоступна: ","Shortcut unavailable: "))+requested+" ("+error+")");
                return false;
            }
        }
        if (!commit())
        {
            if (next!=0) UnregisterHotKey(hwnd,next);
            return false;
        }
        if (hotkeyId!=0) UnregisterHotKey(hwnd,hotkeyId);
        hotkeyId = next;
        registeredKey = requested;
        return true;
    }

    void ViewWarning(string message) => tray?.ShowBalloonTip(5000,Title,message,Forms.ToolTipIcon.Warning);

    void SetViewOnly(bool enabled)
    {
        if (enabled==viewOnly || shuttingDown || tray==null || (enabled && !IsVisible)) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        int before = (int)GetStyle(hwnd,ExStyle);
        if (enabled) addedStyles = PassiveStyles & ~before;
        int target = enabled ? before | PassiveStyles : before & ~addedStyles;
        bool Apply(int bits)
        {
            changingViewStyle=true;
            try { SetWindowLongPtr(hwnd,ExStyle,bits); }
            finally { changingViewStyle=false; }
            // FRAMECHANGED without moving, sizing, activating or changing z-order.
            return SetWindowPos(hwnd,0,0,0,0,0,0x37) && (int)GetStyle(hwnd,ExStyle)==bits;
        }
        if (!Apply(target) || (enabled && (addedStyles & Layered)!=0 &&
            !SetLayeredWindowAttributes(hwnd,0,255,2)))
        {
            Apply(before);
            ViewWarning(T("Не удалось изменить режим окна","Could not switch window mode"));
            return;
        }
        viewOnly = enabled;
        if (viewItem!=null) viewItem.Checked = enabled;
        IsHitTestVisible = !enabled;
        if (enabled)
        {
            snow.Release();
            Mouse.Capture(null);
            Keyboard.ClearFocus();
            if (IsActive) SetActiveWindow(0);
        }
        UpdateStatus();
    }
}
