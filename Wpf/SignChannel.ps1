param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$KeyPath,
    [switch]$Bridge
)
$ErrorActionPreference='Stop'
if(!$Bridge){throw 'Use SignBetaCatalog.ps1 for SemVer beta packages'}
$version='1.2.0-e.3'
$channel='beta'
$label=$version
if($version -match '^(\d+\.\d+)\.0-e\.(\d+)$') {
    $channel='beta'
    $label="$($Matches[1]).e$($Matches[2])"
}
$zip=Get-Item -LiteralPath $Archive
if($zip.Name -cne "DesktopWidget-$label-win-x64.zip") {throw 'Unexpected file name'}
$hash=(Get-FileHash -LiteralPath $zip.FullName).Hash
$rsa=[Security.Cryptography.RSA]::Create()
try {
    $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes((Resolve-Path $KeyPath).Path),$null,'CurrentUser')
    $read=0
    $rsa.ImportPkcs8PrivateKey($bytes,[ref]$read)
    if($rsa.ExportSubjectPublicKeyInfoPem().Replace("`r","").Trim() -ne (Get-Content "$PSScriptRoot/publisher.pem" -Raw).Replace("`r","").Trim()){ throw 'Wrong publisher key' }
    $message=[Text.Encoding]::UTF8.GetBytes("DesktopWidget|win-x64|$channel|$version|$hash")
    $sig=$rsa.SignData($message,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)
    $out=Join-Path $zip.DirectoryName 'channel.json'
    [ordered]@{Channel=$channel;Version=$version;Sha256=$hash;Signature=[Convert]::ToBase64String($sig)} |
        ConvertTo-Json | Out-File -LiteralPath $out -Encoding utf8NoBOM -NoClobber
    $out
} finally {
    if($bytes){[Array]::Clear($bytes,0,$bytes.Length)}
    $rsa.Dispose()
}
