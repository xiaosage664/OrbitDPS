$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$tag = (Get-Content -Raw -LiteralPath "$PSScriptRoot/VERSION").Trim()
if ($tag -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid VERSION' }
$d = "out/v$tag"
$package = "$d/Package"
$nsis = Join-Path ${env:ProgramFiles(x86)} 'NSIS\Bin\makensis.exe'
if (!(Test-Path $nsis)) { throw 'Install NSIS 3.x first.' }
if (Test-Path $package) { throw "Use a fresh output directory. Archive existing $package before rebuilding." }
if ((Get-Item "$d/Client/Orbit.exe").VersionInfo.ProductVersion -ne $tag -or (Get-Item "$d/Server/OrbitServer.exe").VersionInfo.ProductVersion -ne $tag) { throw "Build v$tag first." }
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } elseif (Test-Path '.tmp/.nuget/packages') { '.tmp/.nuget/packages' } else { "$HOME/.nuget/packages" }
function Copy-OrbitRuntime([string]$folder,[string]$dest) {
    $source = (Resolve-Path "$d/$folder").Path
    if (Test-Path "$source/OrbitUpdates") { throw 'Publish to a clean directory before packaging.' }
    New-Item -Type Directory -Force "$dest/$folder" | Out-Null
    foreach ($f in Get-ChildItem $source -Recurse -File) {
        if ($f.Name -eq 'server.txt' -or $f.Extension -eq '.pdb') {continue}
        $relative = [IO.Path]::GetRelativePath($source,$f.FullName)
        if ($relative -notmatch '^(?:[\w-]+\\)?[\w.+-]+\.(dll|exe|deps\.json|runtimeconfig\.json|staticwebassets\.endpoints\.json|txt|xml|dat|config)$') {throw "Unexpected file: $relative"}
        $target = "$dest/$folder/$relative"
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item -LiteralPath $f.FullName -Destination $target
    }
    $framework = if ($folder -eq 'Client') { 'windowsdesktop' } else { 'aspnetcore' }
    foreach ($lib in 'netcore',$framework) {
        $version = (Get-Content "$source/$(@{Client='Orbit';Server='OrbitServer'}[$folder]).deps.json" -Raw |ConvertFrom-Json -AsHashtable).libraries.Keys |
           Where-Object {$_ -like "runtimepack.Microsoft.$lib.App.Runtime.win-x64/*"} | Select-Object -First 1
        if (!$version) { throw "Missing $lib runtime version" }
        $path = "$nuget/microsoft.$lib.app.runtime.win-x64/$($version.Split('/')[-1])"
        $notices = Get-ChildItem -Path $path -File | Where-Object Name -Match '^(LICENSE(\.txt)?|THIRD-PARTY-NOTICES\.txt)$'
        if (!$notices) {throw "No license for $lib"}
        foreach ($file in $notices) {
            $name = if ($file.Extension) {$file.Name} else {'LICENSE.txt'}
            Copy-Item $file.FullName "$dest/$folder/$lib-$name"
        }
    }
}
$client = "$package/Client/Orbit-$tag"
$local = "$package/Local/Orbit-$tag"
Copy-OrbitRuntime Client $client
New-Item "$client/Client/server.txt" -ItemType File | Out-Null
Copy-Item LICENSE,Unified/Public.cmd,Manual.html -Destination $client
Copy-Item Deploy/client-guide.txt "$client/README.txt"
New-Item -ItemType Directory -Force "$package/Local" | Out-Null
Copy-Item $client -Recurse -Destination $local
Copy-OrbitRuntime Server $local
Copy-Item Unified/Start.cmd,Unified/AdminDemo.cmd,Unified/Server.cmd,Unified/Demo.cmd,Unified/README.md,"开发工具/启动服务监控.cmd","开发工具/打开本机管理后台.cmd" -Destination $local
$base = (Resolve-Path $client).Path
$remove = foreach ($file in (Get-ChildItem $base -Recurse -File | Where-Object Name -ne 'server.txt')) {
    'Delete "$INSTDIR\' + [IO.Path]::GetRelativePath($base,$file.FullName) + '"'
}
$remove += foreach ($dir in (Get-ChildItem $base -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) {
    'RMDir "$INSTDIR\' + [IO.Path]::GetRelativePath($base,$dir.FullName) + '"'
}
Set-Content "$package/remove.nsh" $remove -Encoding utf8BOM
$compiler = Start-Process -FilePath $nsis -ArgumentList '/V3',"/DORBIT_VERSION=$tag",'/INPUTCHARSET','UTF8','Installer\Orbit.nsi' -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput "$d/nsis.log" -RedirectStandardError "$d/nsis-error.log"
if ($compiler.ExitCode) {Get-Content "$d/nsis.log","$d/nsis-error.log" -Tail 8;throw 'NSIS failed'}
foreach ($edition in 'Client','Local') {
    [IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path "$package/$edition").Path, (Join-Path (Resolve-Path $d).Path "Orbit-$edition-v$tag-win-x64.zip"))
}
$hashes = Get-ChildItem "$d/Orbit-*-v$tag-*" -File | ForEach-Object { (Get-FileHash $_.FullName).Hash.ToLowerInvariant() + '  ' + $_.Name }
Set-Content "$d/SHA256.txt" $hashes -Encoding ascii
$hashes
