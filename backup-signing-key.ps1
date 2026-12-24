#Requires -Version 7.4
# For the release maintainer only. No signing key bytes or passwords are printed.
param([Parameter(Mandatory)][string]$Path, [switch]$Restore)
$ErrorActionPreference = 'Stop'
if (![IO.Path]::IsPathFullyQualified($Path) -or ![IO.Path]::GetExtension($Path).Equals('.p8')) { throw 'Choose an absolute .p8 path outside the project' }
$Path = [IO.Path]::GetFullPath($Path)
if ($Path.StartsWith("$PSScriptRoot\",[StringComparison]::OrdinalIgnoreCase)) { throw 'Use a secure location outside the project' }
$dir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OrbitDPS-Signing'
$secret = Join-Path $dir 'release-v1.dpapi'
$expected = (Get-Content -LiteralPath "$PSScriptRoot/Unified/ReleaseKey.txt" -Raw).Trim()
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
function Save-NewOrbitKey([string]$FilePath, [byte[]]$Bytes) {
    $file = [IO.File]::Open($FilePath,'CreateNew','Write','None')
    try { $file.Write($Bytes,0,$Bytes.Length) } finally { $file.Dispose() }
}
function Test-OrbitPublicKey($Signer) {
    if ([Convert]::ToBase64String($Signer.ExportSubjectPublicKeyInfo()) -cne $expected) { throw 'Public key mismatch' }
}
$answer = Read-Host 'Backup password (16 or more characters)' -AsSecureString
if ($answer.Length -lt 16) { throw 'Password too short' }
$key = [Security.Cryptography.ECDsa]::Create()
$check = [Security.Cryptography.ECDsa]::Create()
$raw = $null
try {
    $password = [Text.Encoding]::UTF8.GetBytes([Net.NetworkCredential]::new('', $answer).Password)
    $read = 0
    if ($Restore) {
        $key.ImportEncryptedPkcs8PrivateKey($password,[IO.File]::ReadAllBytes($Path),[ref]$read)
        Test-OrbitPublicKey $key
        $raw = $key.ExportPkcs8PrivateKey()
        [IO.Directory]::CreateDirectory($dir) | Out-Null
        Save-NewOrbitKey $secret ([Security.Cryptography.ProtectedData]::Protect($raw,$null,$scope))
    } else {
        $raw = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret),$null,$scope)
        $key.ImportPkcs8PrivateKey($raw,[ref]$read)
        Test-OrbitPublicKey $key
        $pbe = [Security.Cryptography.PbeParameters]::new([Security.Cryptography.PbeEncryptionAlgorithm]::Aes256Cbc,[Security.Cryptography.HashAlgorithmName]::SHA256,600000)
        $bytes = $key.ExportEncryptedPkcs8PrivateKey($password,$pbe)
        $check.ImportEncryptedPkcs8PrivateKey($password,$bytes,[ref]$read)
        Test-OrbitPublicKey $check
        Save-NewOrbitKey $Path $bytes
    }
    Write-Output 'Signing key verified and saved'
} finally {
    if ($raw) { [Array]::Clear($raw,0,$raw.Length) }
    if ($password) { [Array]::Clear($password,0,$password.Length) }
    $answer.Dispose()
    $key.Dispose()
    $check.Dispose()
}
