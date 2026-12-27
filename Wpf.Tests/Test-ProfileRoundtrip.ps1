param([Parameter(Mandatory)][string]$OldZip,[Parameter(Mandatory)][string]$NewBuild)
$ErrorActionPreference='Stop'
$root=New-Item -ItemType Directory -Path "dist/profile-$([guid]::NewGuid().ToString('N'))"
Expand-Archive -LiteralPath $OldZip -DestinationPath $root
$dir=New-Item -ItemType Directory -Path "$root/Data"
Copy-Item "$root/DesktopWidget.exe" "$root/old.exe"
Copy-Item "$NewBuild/DesktopWidget.exe" "$root/new.exe"
$profile="$dir/profile.json"
$side="$dir/profile.v2.json"
'{"settings":{"modules":["notes"],"width":380,"height":330},"notes":"fixture"}'|Set-Content $profile -Encoding utf8NoBOM
function Invoke-WidgetFixture([string]$binary,[scriptblock]$test){
    for($retry=0;;$retry++){
        try { Copy-Item "$root/$binary.exe" "$root/DesktopWidget.exe" -Force;break }
        catch [System.IO.IOException] { if($retry -ge 20){throw}; Start-Sleep -Milliseconds 250 }
    }
    $p=Start-Process -FilePath "$root/DesktopWidget.exe" -ArgumentList '--portable' -PassThru -WindowStyle Hidden
    try {
        if(!$p.WaitForInputIdle(20000)){throw "No UI $binary"}
        for($i=0;$i -lt 100;$i++){
            Start-Sleep -Milliseconds 120
            if($p.HasExited){throw "Early exit $binary"}
            if(Test-Path "$dir/profile.pending"){continue}
            try {
                if((& $test)){Write-Output "PASS $binary";return}
            } catch [System.IO.IOException] { continue }
        }
        throw "Profile not written by $binary"
    } finally { if(!$p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose() }
}
Invoke-WidgetFixture new { (Test-Path $side) -and !(Test-Path "$dir/profile.pending") }
$extension=Get-Content $side -Raw|ConvertFrom-Json -AsHashtable
$extension.fields.city_prompt_seen=$true
$extension.fields.clip_consent=$false
$extension.fields.clip_background=$false
$extension.theme='navy'
$extension.modules=@('calculator','notes')
$extension.fields.layout_id='work'
$extension.fields.layouts=@(
    @{id='default';name='Default';visible=@('calculator','notes');order=@('calculator','notes')},
    @{id='work';name='Work';visible=@('json','notes');order=@('json','notes')}
)
$extension|ConvertTo-Json -Depth 30|Set-Content $side -Encoding utf8NoBOM
$legacy=Get-Content $profile -Raw|ConvertFrom-Json
$legacy.notes='edited during rollback'
$legacy.settings.modules=@('timer','tasks')
$legacy.settings.theme='navy'
$legacy.settings.timer_seconds=987
$legacy.settings.clip_paused=$true
$legacy.settings.width=200
$legacy|ConvertTo-Json -Depth 30|Set-Content $profile -Encoding utf8NoBOM
$before=(Get-FileHash $side).Hash
Invoke-WidgetFixture old { (Get-Content $profile -Raw|ConvertFrom-Json).settings.width -ge 280 }
if((Get-FileHash $side).Hash -ne $before){throw 'Old client altered sidecar'}
Invoke-WidgetFixture new {
    # Give ReplaceFile a delete-sharing reader even when sampling during the commit.
    $stream=[IO.File]::Open($side,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    try { $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
    finally { $stream.Dispose() }
    $hash -ne $before -and !(Test-Path "$dir/profile.pending")
}
$returned=Get-Content $side -Raw|ConvertFrom-Json
$saved=Get-Content $profile -Raw|ConvertFrom-Json
if(($returned.modules -join ',') -ne 'tasks,timer,json' -or
   ($saved.settings.modules -join ',') -ne 'tasks,timer'){throw 'Wrong module selection or order'}
if($returned.fields.PSObject.Properties['layouts'] -or $returned.fields.PSObject.Properties['layout_id']){
    throw 'Obsolete layout settings persisted'
}
if(!$returned.fields.city_prompt_seen -or $false -ne $returned.fields.clip_consent -or
   $false -ne $returned.fields.clip_background -or !$saved.settings.clip_paused -or
   $returned.theme -ne 'navy' -or $saved.settings.theme -ne 'navy' -or $saved.settings.timer_seconds -ne 987 -or
   $saved.notes -ne 'edited during rollback'){throw 'Lost edits'}
'PASS e2 roundtrip'
