#Requires -Version 7.4
param([switch]$Initialize)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$dir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OrbitDPS-Signing'
$secret = Join-Path $dir 'release-v1.dpapi'
$public = 'Unified/ReleaseKey.txt'
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    if ($Initialize) {
        if ((Test-Path -LiteralPath $secret) -or (Test-Path -LiteralPath $public)) { throw 'Existing key, refusing replacement.' }
        [IO.Directory]::CreateDirectory($dir) | Out-Null
        $raw = $key.ExportPkcs8PrivateKey()
        try {
            $encrypted = [Security.Cryptography.ProtectedData]::Protect($raw,$null,$scope)
            $file = [IO.File]::Open($secret,'CreateNew','Write','None')
            try { $file.Write($encrypted,0,$encrypted.Length) } finally { $file.Dispose() }
        } finally { [Array]::Clear($raw,0,$raw.Length) }
        Set-Content -LiteralPath $public -Value ([Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())) -Encoding ascii
        Write-Output 'Created user-protected signing key and public verification key'
        return
    }
    $raw = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret),$null,$scope)
    try {
        $read = 0
        $key.ImportPkcs8PrivateKey($raw,[ref]$read)
        if ($read -ne $raw.Length) { throw 'Invalid key' }
    } finally { [Array]::Clear($raw,0,$raw.Length) }
    if ([Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne (Get-Content $public -Raw).Trim()) { throw 'Wrong release key' }
    $tag = (Get-Content VERSION -Raw).Trim()
    if ($tag -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
    $folder = Join-Path $PSScriptRoot "out/v$tag"
    $path = Join-Path $folder 'SHA256.txt'
    $expected = @("Orbit-Client-v$tag-win-x64.zip","Orbit-Local-v$tag-win-x64.zip","Orbit-Server-v$tag-linux-x64.tar.gz","Orbit-Setup-v$tag-win-x64.exe")
    $bytes = [IO.File]::ReadAllBytes($path)
    $lines = [Text.Encoding]::ASCII.GetString($bytes).TrimEnd().Split([char]10)
    if ($lines.Count -ne 4) { throw 'Missing or unexpected assets' }
    foreach ($name in $expected) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash.ToLowerInvariant()
        if (($lines | ForEach-Object { $_.TrimEnd() }) -cnotcontains "$hash  $name") { throw "Wrong hash for $name" }
    }
    $alg = [Security.Cryptography.HashAlgorithmName]::SHA256
    $sig = $key.SignData($bytes,$alg)
    if ($sig.Length -ne 64 -or !$key.VerifyData($bytes,$sig,$alg)) { throw 'Signature failed' }
    [IO.File]::WriteAllBytes("$path.sig",$sig)
    Write-Output "Verified and signed v$tag"
} finally { $key.Dispose() }
