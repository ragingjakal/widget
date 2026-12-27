param([Parameter(Mandatory)][string]$SourceZip,[Parameter(Mandatory)][string]$Sha256,[Parameter(Mandatory)][string]$Target,[Parameter(Mandatory)][string]$TargetExeHash,[switch]$OfflineProbe)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class WidgetWindows {
[DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr parent,int id);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,int message,IntPtr wp,IntPtr lp);
public delegate bool Visit(IntPtr hwnd,IntPtr data);
[DllImport("user32.dll")] public static extern bool EnumWindows(Visit cb,IntPtr data);
[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
[DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
struct Rect{public int x,y,xx,yy;}
[DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder buf,int limit);
public static IntPtr Prompt(int pid){IntPtr ret=IntPtr.Zero; EnumWindows((h,d)=>{uint id;var buf=new System.Text.StringBuilder(100);GetWindowThreadProcessId(h,out id);if(id==pid && GetClassName(h,buf,100)>0 && buf.ToString()=="#32770"){ret=h;return false;}return true;},IntPtr.Zero);return ret;}
public static IntPtr Find(int pid){IntPtr ret=IntPtr.Zero; EnumWindows((h,d)=>{uint id;Rect r;GetWindowThreadProcessId(h,out id);if(id==pid && GetWindowRect(h,out r) && r.xx-r.x>=270 && r.yy-r.y>200){ret=h;return false;}return true;},IntPtr.Zero);return ret;}
}
'@
$dir=(New-Item -ItemType Directory -Path "dist/live-$([guid]::NewGuid().ToString('N'))").FullName
if((Get-FileHash -LiteralPath $SourceZip).Hash -cne $Sha256){throw 'Wrong package'}
Expand-Archive -LiteralPath $SourceZip -DestinationPath $dir
New-Item -ItemType Directory "$dir/Data"|Out-Null
'{"settings":{"modules":["notes","tasks"],"theme":"navy","width":420,"height":450,"topmost":false},"notes":"Live beta test"}'|Set-Content "$dir/Data/profile.json" -Encoding utf8NoBOM
$exe=Join-Path $dir 'DesktopWidget.exe'
$start=[Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
"Testing $start in $dir"
$p=Start-Process $exe -WorkingDirectory $dir -ArgumentList --portable -WindowStyle Hidden -PassThru
function Get-WidgetNodes { $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) }
function Invoke-WidgetButton([string]$label,[int]$seconds=20){
 $end=[DateTime]::UtcNow.AddSeconds($seconds)
 do {
    Start-Sleep -Milliseconds 250
    $button=Get-WidgetNodes|Where-Object {$_.Current.Name -eq $label -and $_.Current.ClassName -eq "Button"}|Select-Object -First 1
    if($button -and $button.Current.IsEnabled){
       $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
       "Invoked $label"
       return
    }
 }while([DateTime]::UtcNow -lt $end)
 (Get-WidgetNodes|ForEach-Object {$_.Current.Name})|Select-Object -Last 14|Write-Output
 throw "Missing $label"
}
try{
 if(!$p.WaitForInputIdle(40000)){throw "No UI"}
 Start-Sleep -Milliseconds 1900
 $win=[System.Windows.Automation.AutomationElement]::FromHandle([WidgetWindows]::Find($p.Id))
 if(!$win.Current.Name.StartsWith('Desktop Widget')){throw "Not a widget"}
 Invoke-WidgetButton 'Настройки'
 Start-Sleep -Milliseconds 750
 Invoke-WidgetButton 'Проверить обновления'
 if($OfflineProbe){Start-Sleep -Seconds 3;(Get-WidgetNodes|ForEach-Object {$_.Current.Name})|Select-Object -Last 10;return}
 Invoke-WidgetButton "Установить $Target" 35
 $end=[DateTime]::UtcNow.AddSeconds(12)
 do {
    Start-Sleep -Milliseconds 180
    if($p.HasExited -or (Get-ChildItem -LiteralPath $dir -Directory -Force -Filter '.widget-stage-*')){break}
    $popup=[WidgetWindows]::Prompt($p.Id)
    $dialog=if($popup){[System.Windows.Automation.AutomationElement]::FromHandle($popup)}
    if($dialog){
       $nodes=$dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
       if(!($nodes|Where-Object {$_.Current.Name -match 'Виджет закроется|Установить обновление'})){throw 'Unexpected prompt'}
       $yes=[WidgetWindows]::GetDlgItem($popup,6)
       if(!$yes -or ![WidgetWindows]::PostMessage($yes,0xf5,0,0)){throw "No affirmative button"}
       "Confirmed update"
       break
    }
 }while([DateTime]::UtcNow -lt $end)
 if(!$dialog -and !$p.HasExited -and !(Get-ChildItem -LiteralPath $dir -Directory -Force -Filter '.widget-stage-*')){throw 'No confirmation'}
 if(!$p.WaitForExit(260000)){(Get-WidgetNodes|ForEach-Object {$_.Current.Name})|Select-Object -Last 12;throw 'Download failed'}
 $end=[DateTime]::UtcNow.AddSeconds(150)
 do{
   Start-Sleep -Milliseconds 500
   $new=Get-Process DesktopWidget -ErrorAction Ignore|Where-Object {$_.Path -eq $exe -and $_.Id -ne $p.Id}|Select-Object -First 1
   if($new){
     if(!$new.WaitForInputIdle(40000)){throw 'No startup'}
     Start-Sleep -Seconds 3
     if($new.HasExited -or !$new.Responding -or (Get-FileHash -LiteralPath $exe).Hash -ne $TargetExeHash){throw 'Wrong binary'}
     $profile=Get-Content "$dir/Data/profile.json" -Raw|ConvertFrom-Json
     if($profile.notes -ne 'Live beta test' -or $profile.settings.theme -ne 'navy'){throw 'Lost edits'}
     "PASS real download $start -> $($new.MainModule.FileVersionInfo.ProductVersion), PID $($new.Id), hash and profile"
     return
   }
 }while([DateTime]::UtcNow -lt $end)
 throw 'No restart'
}finally{
 Get-Process DesktopWidget -ErrorAction Ignore|Where-Object {$_.Path -eq $exe}|ForEach-Object {if(!$_.HasExited){$_.Kill();$_.WaitForExit()}}
}
