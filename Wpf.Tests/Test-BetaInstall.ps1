#requires -Version 7.5
param(
    [Parameter(Mandatory,ParameterSetName='Bridge')][string]$E2Dir,
    [Parameter(Mandatory,ParameterSetName='Bridge')][string]$BridgeDir,
    [Parameter(Mandatory,ParameterSetName='Beta')][string]$PreviousBetaDir,
    [Parameter(Mandatory)][string]$BetaDir,
    [switch]$UserProfile,
    [switch]$FailStartup
)
$ErrorActionPreference='Stop'
$root=[IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot "../dist/beta-install-$([guid]::NewGuid().ToString('N'))")).FullName
$exe=Join-Path $root 'DesktopWidget.exe'
$directory=Join-Path $root 'Data'
$mode=@('--portable')
if($UserProfile){
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes(($root+'\').ToUpperInvariant()))).Substring(0,16)
    $directory=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "DesktopWidget.Wpf.Next/$hash"
    if(Test-Path -LiteralPath $directory){throw 'Refusing to overwrite an existing profile'}
    $mode=@()
}
$data=[IO.Directory]::CreateDirectory($directory).FullName
$profile=Join-Path $data 'profile.json'
$side=Join-Path $data 'profile.v2.json'
$previous=Join-Path $root '.widget-previous'
$failure=Join-Path $root '.widget-update-failed'
$paths=[Collections.Generic.List[string]]::new()
$paths.Add($exe)
Write-Output "Fixture $root ($data)"

function Assert-Publisher([byte[]]$Message,[string]$Signature) {
    if(!$rsa.VerifyData($Message,[Convert]::FromBase64String($Signature),
        [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)){
        throw 'Invalid publisher signature'
    }
}

function Read-Package([string]$Dir,[string]$Version,[string]$Label,[string]$Manifest,[switch]$Extract) {
    $folder=(Resolve-Path -LiteralPath $Dir).Path
    $manifestPath=Join-Path $folder $Manifest
    $zip=Join-Path $folder "DesktopWidget-$Label-win-x64.zip"
    $document=Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if($Manifest -eq 'channel.json'){
        if($document.Channel -cne 'beta' -or $document.Version -cne $Version){throw "Unexpected channel or version in $manifestPath"}
        $hash=$document.Sha256
        Assert-Publisher ([Text.Encoding]::UTF8.GetBytes("DesktopWidget|win-x64|beta|$Version|$hash")) $document.Signature
    } else {
        $payload=[Convert]::FromBase64String($document.Payload)
        Assert-Publisher ([byte[]]([Text.Encoding]::ASCII.GetBytes("DesktopWidget|catalog|1`n")+$payload)) $document.Signature
        $catalog=[Text.Encoding]::UTF8.GetString($payload) | ConvertFrom-Json
        $entries=@($catalog.Entries | Where-Object { $_.Version -ceq $Version -and $_.Kind -ceq 'modern' })
        if($catalog.Channel -cne 'beta' -or $catalog.Generation -cne 'wpf' -or $entries.Count -ne 1){throw 'Missing beta catalog entry'}
        $hash=$entries[0].Sha256
    }
    $stream=[IO.File]::OpenRead($zip)
    try {
        if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -cne $hash){throw "Invalid SHA256 $zip"}
        $stream.Position=0
        $archive=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Read)
        try {
            $files=@{}
            foreach($entry in $archive.Entries){
                if($entry.FullName -cnotmatch '^(licenses/)?[a-zA-Z0-9_.-]+$'){throw "Unexpected entry $($entry.FullName)"}
                $source=$entry.Open()
                try { $files.Add($entry.FullName,[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($source))) }
                finally { $source.Dispose() }
            }
            if($Extract){[IO.Compression.ZipFileExtensions]::ExtractToDirectory($archive,$root)}
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    return @{Version=$Version;Files=$files;Zip=$zip;Manifest=$manifestPath}
}

function Assert-Installation([string]$Folder,$Package) {
    foreach($name in $Package.Files.Keys){
        if((Get-FileHash -LiteralPath (Join-Path $Folder $name) -Algorithm SHA256).Hash -cne $Package.Files[$name]){
            throw "File mismatch $Folder/$name"
        }
    }
    if([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Folder 'DesktopWidget.exe')).ProductVersion.Split('+')[0] -cne $Package.Version){
        throw "Unexpected EXE version in $Folder"
    }
}

function Get-FixtureProcess {
    Get-Process -Name DesktopWidget -ErrorAction SilentlyContinue | Where-Object { $_.Path -in $paths }
}

function Stop-FixtureProcess([Diagnostics.Process]$Process) {
    if(!$Process.HasExited -and $Process.Path -in $paths){
        $Process.Kill()
        if(!$Process.WaitForExit(10000)){throw "Fixture process still running $($Process.Id)"}
    }
    $Process.Dispose()
}

function Wait-Installation($Package,[string]$Notes) {
    $deadline=[DateTime]::UtcNow.AddSeconds(75)
    do {
        Start-Sleep -Milliseconds 150
        $app=Get-FixtureProcess | Where-Object { $_.Path -eq $exe } | Select-Object -First 1
        if(!$app -or (Test-Path -LiteralPath "$data/profile.pending")){continue}
        try { $saved=Get-Content -LiteralPath $profile -Raw | ConvertFrom-Json }
        catch [IO.IOException] { continue }
        if($saved.settings.width -lt 280){continue}
        if(!$app.WaitForInputIdle(10000) -or $app.HasExited -or !$app.Responding){throw 'Widget did not become ready'}
        if($app.MainModule.FileVersionInfo.ProductVersion.Split('+')[0] -cne $Package.Version){throw 'Wrong running widget version'}
        Assert-Installation $root $Package
        if($saved.notes -cne $Notes -or $saved.settings.theme -ne 'navy' -or
            ($saved.settings.modules -join ',') -ne 'notes,tasks' -or $saved.settings.timer_seconds -ne 987 -or
            $saved.tasks[0].text -cne 'Проверка задачи'){throw "Lost profile data in $($Package.Version)"}
        if($Package.Version -ne '1.2.0-e.2'){
            $extra=Get-Content -LiteralPath $side -Raw | ConvertFrom-Json
            if($extra.schema -ne 2 -or ($extra.modules -join ',') -ne 'notes,tasks' -or
                $extra.theme -ne 'navy' -or $false -ne $extra.fields.clip_consent){throw 'Bad profile extension'}
        }
        if($app.HasExited){throw "Early exit $($Package.Version)"}
        Write-Output "PASS $($Package.Version) pid=$($app.Id) files, startup and profile"
        Stop-FixtureProcess $app
        return
    } while([DateTime]::UtcNow -lt $deadline)
    throw "Timeout waiting for $($Package.Version) to save portable profile"
}

function Invoke-FixtureUpdate($Target,[switch]$BlockStartup) {
    $stage=[IO.Directory]::CreateDirectory((Join-Path $root ".widget-stage-$([guid]::NewGuid().ToString('N'))")).FullName
    $helper=Join-Path $stage 'DesktopWidget.exe'
    $paths.Add($helper)
    Copy-Item -LiteralPath $exe -Destination $helper
    Copy-Item -LiteralPath $Target.Manifest -Destination $stage
    Copy-Item -LiteralPath $Target.Zip -Destination "$stage/package.zip"
    $lock=$null
    try {
        if($BlockStartup){$lock=[IO.File]::Open("$data/profile.lock",'OpenOrCreate','ReadWrite','None')}
        $worker=Start-Process -FilePath $helper -WorkingDirectory $stage -ArgumentList (@('beta','--apply')+$mode) -PassThru -WindowStyle Hidden
        if($BlockStartup){
            $deadline=[DateTime]::UtcNow.AddSeconds(180)
            do {
                Start-Sleep -Milliseconds 35
                if($worker.HasExited){throw 'Helper exited before recovery'}
                if((Test-Path -LiteralPath $failure) -and
                    [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion.Split('+')[0] -eq $prior.Version){
                    $lock.Dispose()
                    $lock=$null
                    break
                }
            } while([DateTime]::UtcNow -lt $deadline)
            if($lock){throw 'Startup did not fail and restore the prior version in time'}
        }
        if(!$worker.WaitForExit(180000) -or $worker.ExitCode -ne 0){throw "Update helper failed $helper"}
        $worker.Dispose()
    } finally { if($lock){$lock.Dispose()} }
}

$rsa=[Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportFromPem([IO.File]::ReadAllText((Join-Path $PSScriptRoot '../Wpf/publisher.pem')))
    if($PreviousBetaDir){
        $initial=Read-Package $PreviousBetaDir '1.5.0-beta.1' '1.5.0-beta.1' 'catalog-v1.json' -Extract
        $beta=Read-Package $BetaDir '1.6.0-beta.1' '1.6.0-beta.1' 'catalog-v1.json'
    } else {
        $initial=Read-Package $E2Dir '1.2.0-e.2' '1.2.e2' 'channel.json' -Extract
        $bridge=Read-Package $BridgeDir '1.2.0-e.3' '1.2.e3' 'channel.json'
        $beta=Read-Package $BetaDir '1.5.0-beta.1' '1.5.0-beta.1' 'catalog-v1.json'
    }
} finally { $rsa.Dispose() }

try {
    Assert-Installation $root $initial
    $seed=@{settings=@{width=200;height=340;theme='navy';modules=@('notes','tasks');timer_seconds=987}
        notes='Заметка e2';tasks=@(@{text='Проверка задачи';done=$false});reminders=@()}
    $seed | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $profile -Encoding utf8NoBOM
    $launch=@{}
    if(!$UserProfile){ $launch.ArgumentList=$mode }
    Start-Process -FilePath $exe -WorkingDirectory $root @launch -WindowStyle Hidden
    Wait-Installation $initial $seed.notes
    $prior=$initial
    foreach($target in @($bridge,$beta)){
        if(!$target){continue}
        # A fresh width correction proves that this particular launch read and saved the portable profile.
        $state=Get-Content -LiteralPath $profile -Raw | ConvertFrom-Json
        $state.notes="Заметка перед $($target.Version)"
        $state.settings.width=200
        $state | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $profile -Encoding utf8NoBOM
        $block=$FailStartup -and $target.Version -eq $beta.Version
        Invoke-FixtureUpdate $target -BlockStartup:$block
        if($block){
            Wait-Installation $prior $state.notes
            Assert-Installation $previous $beta
            Write-Output 'PASS rejected startup and automatic rollback'
        } else {
            if(Test-Path -LiteralPath $failure){throw 'Unexpected failed startup'}
            Wait-Installation $target $state.notes
            Assert-Installation $previous $prior
            $prior=$target
        }
    }
} finally {
    foreach($p in Get-FixtureProcess){Stop-FixtureProcess $p}
}
