#requires -Version 7.5
param([Parameter(Mandatory)][string]$Archive,[Parameter(Mandatory)][string]$KeyPath,[string]$PreviousCatalog)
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
$rsa=[Security.Cryptography.RSA]::Create()
try {
    $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes((Resolve-Path $KeyPath).Path),$null,'CurrentUser')
    $read=0
    $rsa.ImportPkcs8PrivateKey($bytes,[ref]$read)
    if($rsa.ExportSubjectPublicKeyInfoPem().Replace("`r","").Trim() -cne (Get-Content "$PSScriptRoot/publisher.pem" -Raw).Replace("`r","").Trim()){ throw 'Wrong publisher key' }
    $domain=[Text.Encoding]::ASCII.GetBytes("DesktopWidget|catalog|1`n")
    if($PreviousCatalog){
        $prior=Get-Content -LiteralPath $PreviousCatalog -Raw | ConvertFrom-Json
        $oldPayload=[Convert]::FromBase64String($prior.Payload)
        $oldSignature=[Convert]::FromBase64String($prior.Signature)
        if(!$rsa.VerifyData([byte[]]($domain+$oldPayload),$oldSignature,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)){
            throw 'Invalid previous beta catalog signature'
        }
        $old=[Text.Encoding]::UTF8.GetString($oldPayload) | ConvertFrom-Json
        if($old.Schema -ne 1 -or $old.Product -cne 'DesktopWidget' -or $old.Generation -cne 'wpf' -or $old.Channel -cne 'beta' -or $old.Platform -cne 'win-x64'){
            throw 'Expected a WPF beta catalog'
        }
        $catalog.Sequence=[Math]::Max([long]$seconds,[long]$old.Sequence+1)
        $catalog.Entries=@($entry)+@($old.Entries | Where-Object Version -CNE $version)
    }
    $payload=[Text.Encoding]::UTF8.GetBytes(($catalog|ConvertTo-Json -Depth 6 -Compress))
    $message=[byte[]]($domain+$payload)
    $signature=$rsa.SignData($message,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)
    $out=Join-Path $zip.DirectoryName 'catalog-v1.json'
    [ordered]@{Payload=[Convert]::ToBase64String($payload);Signature=[Convert]::ToBase64String($signature)} |
        ConvertTo-Json -Compress | Out-File -LiteralPath $out -Encoding utf8NoBOM -NoClobber
    $out
} finally {
    if($bytes){[Array]::Clear($bytes,0,$bytes.Length)}
    $rsa.Dispose()
}
