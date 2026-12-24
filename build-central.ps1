$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$tag = (Get-Content -Raw -LiteralPath "$PSScriptRoot/VERSION").Trim()
if ($tag -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid VERSION' }
$env:DOTNET_CLI_HOME = "$PSScriptRoot\.tmp"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (Test-Path .sdk/dotnet.exe) {
    $env:DOTNET_ROOT = "$PSScriptRoot\.sdk"
    $env:Path = "$env:DOTNET_ROOT;$env:Path"
}
$release = "out/v$tag"
foreach ($pair in @(@('Central','Server'),@('Checks','Tools'))) {
    dotnet publish $pair[0] -c Release -r win-x64 --self-contained -o "$release/$($pair[1])" --disable-build-servers -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw 'Windows publish failed' }
}
dotnet publish Central -c Release --no-self-contained -p:UseAppHost=false -o "$release/Portable" --disable-build-servers -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Portable publish failed' }
Copy-Item Central/README.md "$release/Server/README.md" -Force
& "$release/Tools/Checks.exe"
if ($LASTEXITCODE) { throw 'Regression failed' }
$extra = @()
if (Test-Path out/v$tag/Client/Orbit.dll) { $extra += "out/v$tag/Client/Orbit.dll" }
& "$release/Tools/Checks.exe" multi "$release/Server/OrbitServer.exe" 120 @extra
if ($LASTEXITCODE) { throw 'Multi-room tests failed' }
