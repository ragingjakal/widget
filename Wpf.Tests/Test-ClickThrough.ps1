# Use a fresh interactive pwsh session from the repository root.
# -SendTestClick moves the pointer briefly over a dedicated receiver.
param([Parameter(Mandatory)][string]$NewBuild,[switch]$SendTestClick)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class WidgetHitTest {
[DllImport("user32.dll")] public static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr info);
public delegate bool Visit(IntPtr hwnd,IntPtr data);
[DllImport("user32.dll")] static extern bool EnumWindows(Visit cb,IntPtr data);
[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
[DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,System.Text.StringBuilder buf,int len);
[DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(System.Drawing.Point pt);
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp);
[DllImport("user32.dll")] public static extern int GetWindowLongW(IntPtr h,int index);
public static IntPtr Find(int pid){IntPtr ret=IntPtr.Zero; EnumWindows((h,d)=>{uint id;var buf=new System.Text.StringBuilder(100);GetWindowThreadProcessId(h,out id);if(id==pid && GetWindowText(h,buf,100)>0 && buf.ToString()=="Desktop Widget"){ret=h;return false;}return true;},IntPtr.Zero);return ret;}
}
'@ -ReferencedAssemblies System.Drawing.Primitives
$root=(Resolve-Path $NewBuild).Path
$fixture=New-Item -ItemType Directory -Path "dist/hit-$([guid]::NewGuid().ToString('N'))"
Copy-Item "$root/DesktopWidget.exe" $fixture
New-Item -ItemType Directory "$fixture/Data"|Out-Null
'{"settings":{"modules":["notes"],"topmost":true,"width":354,"height":330,"view_shortcut":"Ctrl+Shift+Alt+F9"}}'|Set-Content "$fixture/Data/profile.json"
$back=[System.Windows.Forms.Form]::new()
$back.FormBorderStyle='None'
$back.StartPosition='Manual'
$back.Bounds=[System.Drawing.Rectangle]::new(100,100,450,420)
$back.Text='Widget hit test'
$back.TopMost=$true
$p=Start-Process "$fixture/DesktopWidget.exe" -ArgumentList --portable -WindowStyle Hidden -PassThru
function Wait-WidgetEvents([int]$ms){$t=[Diagnostics.Stopwatch]::StartNew();do{[System.Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 20}while($t.ElapsedMilliseconds -lt $ms)}
try{
if(!$p.WaitForInputIdle(18000)){throw "No UI"}
Wait-WidgetEvents 1500
$hwnd=[WidgetHitTest]::Find($p.Id)
if(!$hwnd){throw 'No widget'}
$pt=[Drawing.Point]::new(240,270)
$script:received=0
$back.add_MouseClick({$script:received++})
$back.Show()
[void][WidgetHitTest]::SetWindowPos($hwnd,-1,125,120,350,330,0x50)
Wait-WidgetEvents 400
function Test-WidgetTarget($expected){
 $hit=[WidgetHitTest]::WindowFromPoint($pt)
 "Widget=$hwnd back=$($back.Handle) target=$hit style={0:x}" -f [WidgetHitTest]::GetWindowLongW($hwnd,-20)
 if($expected -ne $hit){throw 'Wrong target'}
}
Test-WidgetTarget $hwnd
[void][WidgetHitTest]::PostMessage($hwnd,0x312,101,0x780007)
Wait-WidgetEvents 650
Test-WidgetTarget $back.Handle
[void][WidgetHitTest]::SetWindowPos($hwnd,-1,125,120,375,345,0x10)
Wait-WidgetEvents 400
Test-WidgetTarget $back.Handle
if($SendTestClick){
$old=[Windows.Forms.Cursor]::Position
try {
 [Windows.Forms.Cursor]::Position=$pt
 Wait-WidgetEvents 100
 if([Windows.Forms.Cursor]::Position -ne $pt -or [WidgetHitTest]::WindowFromPoint($pt) -ne $back.Handle){throw 'Cancelled external input'}
 [WidgetHitTest]::mouse_event(6,0,0,0,0)
 Wait-WidgetEvents 250
 if($script:received -ne 1){throw "Click failed ($script:received)"}
 "PASS click reached second process"
} finally {if([Windows.Forms.Cursor]::Position -eq $pt){[Windows.Forms.Cursor]::Position=$old}}
}
[void][WidgetHitTest]::PostMessage($hwnd,0x312,101,0x780007)
Wait-WidgetEvents 400
Test-WidgetTarget $hwnd
'PASS hit testing before, during and after view only'
}finally{$back.Dispose();if(!$p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
