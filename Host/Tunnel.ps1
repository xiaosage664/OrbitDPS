param([ValidateSet('Start','Check','Forget')][string]$Action='Start')
$ErrorActionPreference = 'Stop'
Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1"
Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1"
$dir = Join-Path $env:LOCALAPPDATA 'OrbitFleetDps'
$tokenFile = Join-Path $dir 'tunnel.dpapi'
$bin = Join-Path $PSScriptRoot 'cloudflared.exe'
if ($Action -eq 'Forget') {
    if(Test-Path -LiteralPath $tokenFile){Remove-Item -LiteralPath $tokenFile}
    Write-Host 'Local tunnel credential removed. Rotate the token in Cloudflare too.'
    return
}
# The Git checkout keeps the verified executable in out\Host. The portable
# package keeps it alongside this script. Never use an arbitrary PATH copy.
if (-not (Test-Path -LiteralPath $bin -PathType Leaf)) {
    $bin = Join-Path (Split-Path -Parent $PSScriptRoot) 'out\Host\cloudflared.exe'
}
if (-not (Test-Path -LiteralPath $bin -PathType Leaf)) {
    Write-Host 'Missing cloudflared.exe. Extract the complete Host-win-x64.zip package and run Host\Start.cmd from that folder.'
    exit 1
}
if ((Get-FileHash -LiteralPath $bin -Algorithm SHA256).Hash -ne '6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264') {
    throw 'Unexpected cloudflared binary. Restore the verified copy.'
}
& $bin --version
if($LASTEXITCODE){throw 'cloudflared failed'}
Write-Host 'Cloudflare public hostname -> HTTP -> 127.0.0.1:18765'
$tcp = New-Object Net.Sockets.TcpClient
try {
    $tcp.Connect('127.0.0.1',18765)
    Write-Host 'Local room port is listening.'
} catch {
    Write-Host 'Local room is offline. Create a room first.'
    if ($Action -eq 'Start') {return}
} finally {$tcp.Dispose()}
if ($Action -eq 'Check') {
    Write-Host ('Stored tunnel credential: ' + (Test-Path -LiteralPath $tokenFile))
    return
}
if (Test-Path -LiteralPath $tokenFile) {
    $secret = Get-Content -LiteralPath $tokenFile -Raw | ConvertTo-SecureString
} else {
    $secret = Read-Host 'Paste only the Cloudflare Tunnel token (hidden)' -AsSecureString
    if ($secret.Length -lt 40) {throw 'Invalid token length'}
    if ((Read-Host 'Save encrypted for this Windows user? [y/N]') -eq 'y') {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        [IO.File]::WriteAllText($tokenFile,(ConvertFrom-SecureString $secret))
    }
}
$ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
try {
    $env:TUNNEL_TOKEN = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr).Trim()
    if($env:TUNNEL_TOKEN -match '\s'){throw 'Paste the token only, not the command.'}
    Write-Host 'Press Ctrl+C to stop the tunnel. Keep this window open during play.'
    & $bin tunnel --no-autoupdate run
    if($LASTEXITCODE){throw 'Tunnel stopped. Check network and token.'}
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
    Remove-Item Env:TUNNEL_TOKEN -ErrorAction SilentlyContinue
    $secret.Dispose()
}
