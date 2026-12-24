$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_HOME = "$PSScriptRoot\.tmp"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (Test-Path .sdk/dotnet.exe) {
    $env:DOTNET_ROOT = "$PSScriptRoot\.sdk"
    $env:Path = "$env:DOTNET_ROOT;$env:Path"
}
$release = 'out/v0.8.0'
foreach ($entry in @(@('App','Orbit'),@('Member','Member'),@('Checks','Tools'))) {
    dotnet publish $entry[0] -c Release -r win-x64 --self-contained -o "$release/$($entry[1])" --disable-build-servers -p:UseSharedCompilation=false
    if ($LASTEXITCODE) {throw 'Publish failed'}
}
Copy-Item README.md "$release/Orbit/README.md" -Force
Copy-Item Member/README.md "$release/Member/README.md" -Force
& "$release/Tools/Checks.exe"
if ($LASTEXITCODE) {throw 'Tests failed'}
& "$release/Tools/Checks.exe" member-check "$release/Member/OrbitMember.dll"
if ($LASTEXITCODE) {throw 'Member integration failed'}
