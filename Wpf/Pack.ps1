param([string]$Destination = (Join-Path $PSScriptRoot '..\dist'),[switch]$Bridge)

$ErrorActionPreference = 'Stop'
$dist = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)).FullName
$publish = Join-Path $dist 'app'
$project = Join-Path $PSScriptRoot 'DesktopWidget.csproj'
$version=([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
if ($Bridge) { $version='1.2.0-e.3' }
if ($version -match '^(\d+\.\d+)\.0-e\.(\d+)$') { $label="$($Matches[1]).e$($Matches[2])" }
elseif ($version -match '^\d+\.\d+\.\d+(-beta\.[1-9]\d*)?$') { $label=$version }
else { throw "Invalid version $version" }
$zip=Join-Path $dist "DesktopWidget-$label-win-x64.zip"
if(Test-Path -LiteralPath $zip){throw "Already exists: $zip"}
$fileVersion=if($Bridge){'1.2.0.3'}else{($version -replace '-beta\.','.') }
dotnet publish $project "-p:Version=$version" "-p:FileVersion=$fileVersion" -c Release -r win-x64 --self-contained true -o $publish -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Ошибка сборки Desktop Widget' }

$assets = Get-Content -Raw (Join-Path $PSScriptRoot 'obj/project.assets.json') | ConvertFrom-Json
$packages = $assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
$config = Get-Content -Raw (Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/win-x64/DesktopWidget.runtimeconfig.json') | ConvertFrom-Json
$versions = @{}
foreach ($item in $config.runtimeOptions.includedFrameworks) { $versions[$item.name] = $item.version }
$core = Join-Path $packages ('microsoft.netcore.app.runtime.win-x64/' + $versions['Microsoft.NETCore.App'])
$desktop = Join-Path $packages ('microsoft.windowsdesktop.app.runtime.win-x64/' + $versions['Microsoft.WindowsDesktop.App'])

$skia = Join-Path $packages 'skiasharp.nativeassets.win32/3.119.1'
Get-Content -LiteralPath (Join-Path $core 'THIRD-PARTY-NOTICES.TXT'), (Join-Path $skia 'LICENSE.txt'), (Join-Path $skia 'THIRD-PARTY-NOTICES.txt') |
    Set-Content -LiteralPath (Join-Path $dist 'notices.txt') -Encoding utf8NoBOM

# Содержимое задано явно. Даже при повторной сборке профиль и кеш не попадут в ZIP.
$files = [ordered]@{
    'DesktopWidget.exe' = Join-Path $publish 'DesktopWidget.exe'
    'catalog.json' = Join-Path $publish 'catalog.json'
    'dota-meta.json' = Join-Path $publish 'dota-meta.json'
    'dota-meta.schema.json' = Join-Path $publish 'dota-meta.schema.json'
    'dota-meta.example.json' = Join-Path $publish 'dota-meta.example.json'
    'DOTA_META_PROMPT.md' = Join-Path $publish 'DOTA_META_PROMPT.md'
    'CHANGES.txt' = Join-Path $PSScriptRoot 'CHANGES.txt'
    'START.txt' = Join-Path $PSScriptRoot 'START.txt'
    'licenses/Inter-OFL.txt' = Join-Path $PSScriptRoot 'Fonts/OFL.txt'
    'licenses/dotnet.txt' = Join-Path $core 'LICENSE.TXT'
    'licenses/windowsdesktop.txt' = Join-Path $desktop 'LICENSE'
    'licenses/third-party-notices.txt' = Join-Path $dist 'notices.txt'
}
$tmp = $zip + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
try {
    $archive = [IO.Compression.ZipFile]::Open($tmp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files.GetEnumerator()) {
            $entry = $archive.CreateEntry($file.Key, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $entry.ExternalAttributes = 0
            $source = [IO.File]::OpenRead($file.Value)
            try {
                $target = $entry.Open()
                try { $source.CopyTo($target) }
                finally { $target.Dispose() }
            } finally { $source.Dispose() }
        }
    } finally { $archive.Dispose() }
    $check = [IO.Compression.ZipFile]::OpenRead($tmp)
    try {
        if ($check.Entries.Count -ne $files.Count) { throw 'Неверный состав архива' }
        foreach ($entry in $check.Entries) {
            $stream = $entry.Open()
            try { $actual = (Get-FileHash -InputStream $stream).Hash }
            finally { $stream.Dispose() }
            if ($actual -ne (Get-FileHash -LiteralPath $files[$entry.FullName]).Hash) { throw $entry.FullName }
        }
    } finally { $check.Dispose() }
    [IO.File]::Move($tmp,$zip,$false)
} finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp } }

Get-FileHash -LiteralPath $files['DesktopWidget.exe'], $zip | Format-List
