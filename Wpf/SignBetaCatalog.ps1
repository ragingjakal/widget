#requires -Version 7.5
param([Parameter(Mandatory)][string]$Archive,[Parameter(Mandatory)][string]$KeyPath)
$ErrorActionPreference='Stop'
$zip=Get-Item -LiteralPath $Archive
$version=([xml](Get-Content "$PSScriptRoot/DesktopWidget.csproj" -Raw)).Project.PropertyGroup.Version
if($version -cnotmatch '^\d+\.\d+\.\d+-beta\.[1-9]\d*$' -or
   $zip.Name -cne "DesktopWidget-$version-win-x64.zip"){throw 'Expected a SemVer beta package'}
$now=[DateTimeOffset]::UtcNow
$seconds=$now.ToUnixTimeSeconds()
$entry=[ordered]@{
    Version=$version; Label=$version; Date=$now.ToString('yyyy-MM-dd'); Kind='modern'
    Sha256=(Get-FileHash -LiteralPath $zip.FullName).Hash
    Url="https://github.com/ragingjakal/widget/releases/download/widget-beta/$($zip.Name)"
}
$catalog=[ordered]@{
    Schema=1; Product='DesktopWidget'; Generation='wpf'; Channel='beta'; Platform='win-x64'
    Sequence=$seconds; IssuedAt=$seconds; ExpiresAt=($seconds+30*86400)
    Entries=@($entry,[ordered]@{Version='1.2.0-e.2';Label='1.2.e2';Date='2026-12-26';Kind='history';Sha256='';Url=''})
}
$payload=[Text.Encoding]::UTF8.GetBytes(($catalog|ConvertTo-Json -Depth 6 -Compress))
$rsa=[Security.Cryptography.RSA]::Create()
try {
    $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes((Resolve-Path $KeyPath).Path),$null,'CurrentUser')
    $read=0
    $rsa.ImportPkcs8PrivateKey($bytes,[ref]$read)
    if($rsa.ExportSubjectPublicKeyInfoPem().Replace("`r","").Trim() -cne (Get-Content "$PSScriptRoot/publisher.pem" -Raw).Replace("`r","").Trim()){ throw 'Wrong publisher key' }
    $message=[byte[]]([Text.Encoding]::ASCII.GetBytes("DesktopWidget|catalog|1`n")+$payload)
    $signature=$rsa.SignData($message,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)
    $out=Join-Path $zip.DirectoryName 'catalog-v1.json'
    [ordered]@{Payload=[Convert]::ToBase64String($payload);Signature=[Convert]::ToBase64String($signature)} |
        ConvertTo-Json -Compress | Out-File -LiteralPath $out -Encoding utf8NoBOM -NoClobber
    $out
} finally {
    if($bytes){[Array]::Clear($bytes,0,$bytes.Length)}
    $rsa.Dispose()
}
