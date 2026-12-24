$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_HOME = "$PSScriptRoot\.tmp"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (Test-Path .sdk/dotnet.exe) {
    $env:DOTNET_ROOT = "$PSScriptRoot\.sdk"
    $env:Path = "$env:DOTNET_ROOT;$env:Path"
}
$d = 'out/v0.9.7/Linux'
$cache = '.tmp/public94'
New-Item -ItemType Directory -Force $cache,$d | Out-Null
$archive = "$cache/caddy.tar.gz"
if (!(Test-Path $archive)) {
    Invoke-WebRequest 'https://github.com/caddyserver/caddy/releases/download/v2.11.9/caddy_2.11.9_linux_amd64.tar.gz' -OutFile $archive
}
if ((Get-FileHash $archive).Hash -ne '5b8cb7faf8726a2028ad96a66e54e6e81e8f361bc6175e5d22bbd997cc5177fb') { throw 'Caddy checksum mismatch' }
tar.exe -xzf $archive -C $d caddy LICENSE
if ($LASTEXITCODE) { throw 'Caddy extraction failed' }
$feeds = @()
if (Test-Path "$cache/microsoft.netcore.app.runtime.linux-x64.10.0.16.nupkg") {
    $feeds = @('--source',"$PWD/$cache",'--source',"$PWD/.tmp/.nuget/packages",'--source',"$HOME/.nuget/packages")
}
dotnet publish Central -c Release -r linux-x64 --self-contained -o "$d/server" --disable-build-servers -p:UseSharedCompilation=false @feeds
if ($LASTEXITCODE) { throw 'Linux publish failed' }
Copy-Item Deploy/* $d -Force
if (!(Test-Path "$d/server/libe_sqlite3.so")) { throw 'SQLite missing' }
tar.exe -czf out/v0.9.7/Orbit-Server-v0.9.7-linux-x64.tar.gz -C $d server caddy LICENSE Caddyfile orbitdps.service orbitproxy.service install.sh update.sh README.md monitor.caddy Admin.md admin.sh
if ($LASTEXITCODE) { throw 'Linux archive failed' }
Get-FileHash out/v0.9.7/Orbit-Server-v0.9.7-linux-x64.tar.gz
