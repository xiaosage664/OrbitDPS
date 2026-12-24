param([ValidateRange(30,3600)][int]$LoadSeconds=120)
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
foreach ($entry in @(@('Unified','Client'),@('Central','Server'),@('Checks','Tools'))) {
    dotnet publish $entry[0] -c Release -m:1 -p:DebugType=None -p:DebugSymbols=false -r win-x64 --self-contained -o "$release/$($entry[1])" --disable-build-servers -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw 'Publish failed' }
}
dotnet build UpdateChecks -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Update checks build failed' }
dotnet run --project UpdateChecks -c Release --no-build -- "$release/Client"
if ($LASTEXITCODE) { throw 'Update verification failed' }
dotnet build AdminChecks -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Admin checks build failed' }
dotnet run --project AdminChecks -c Release --no-build
if ($LASTEXITCODE) { throw 'Admin authorization failed' }
Copy-Item Unified/AdminDemo.cmd,Unified/Start.cmd,Unified/Demo.cmd,Unified/Server.cmd,Unified/Public.cmd,Unified/README.md,"开发工具/启动服务监控.cmd","开发工具/打开本机管理后台.cmd" $release -Force
& "$release/Tools/Checks.exe"
if ($LASTEXITCODE) { throw 'Regression failed' }
& "$release/Tools/Checks.exe" member-check "$release/Client/Orbit.dll"
if ($LASTEXITCODE) { throw 'Client protocol failed' }
foreach ($case in @(@('--preview',"$release/Orbit"),@('--unified-check',"$release/Server/OrbitServer.exe","$release/Orbit"))) {
    $test = Start-Process -FilePath "$release/Client/Orbit.exe" -ArgumentList $case -WindowStyle Hidden -Wait -PassThru
    if ($test.ExitCode) { throw 'See Orbit-*-check.txt and Orbit-unified.txt for client test results.' }
    if ($case[0] -eq '--preview') {
        foreach ($label in 'sort','layout','compact') {
            $result = Get-Content -LiteralPath "$release/Orbit-$label-check.txt" -Raw
            if ($result -notmatch '^PASS') { throw "Preview failed: $label" }
        }
    }
}
& "$release/Tools/Checks.exe" compat "$release/Server/OrbitServer.exe" "$release/Client/Orbit.dll"
if ($LASTEXITCODE) { throw 'Handshake tests failed' }
& "$release/Tools/Checks.exe" proxy "$release/Server/OrbitServer.exe"
if ($LASTEXITCODE) { throw 'Cloudflare tests failed' }
& "$release/Tools/Checks.exe" restart "$release/Server/OrbitServer.exe"
if ($LASTEXITCODE) { throw 'Restart tests failed' }
& "$release/Tools/Checks.exe" guards "$release/Server/OrbitServer.exe"
if ($LASTEXITCODE) { throw 'Guard tests failed' }
& "$release/Tools/Checks.exe" multi "$release/Server/OrbitServer.exe" $LoadSeconds "$release/Client/Orbit.dll"
if ($LASTEXITCODE) { throw 'Two-room load test failed' }
