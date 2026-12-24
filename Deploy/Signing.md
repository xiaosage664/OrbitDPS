# 发行校验与签名

从 v1.0.2 开始，客户端从正式发行页取回 SHA256.txt 及其 64 字节 SHA256.txt.sig，用内置的 ECDSA P-256 公钥验证清单原始字节（SHA-256，IEEE P1363 签名格式），再核对清单中该版本客户端的精确文件名、GitHub 摘要、下载长度、实际摘要和安装版本。不会安装签名缺失、被修改或摘要不一致的更新。旧版首次升级仍由旧客户端完成，Windows 可执行文件没有 Authenticode 签名。

## 手工检查

在 PowerShell 7.4 或更高版本中打开下载文件夹，将同一版本的清单、签名、需要的安装包放在一起。请使用从可信旧副本中取得的 Unified/ReleaseKey.txt，避免公钥与待验证的文件来自同一个未经验证的下载。下例验证目录中已下载的文件，保持清单的原始换行。

~~~powershell
$ErrorActionPreference = 'Stop'
$key = [Security.Cryptography.ECDsa]::Create()
$read = 0
$key.ImportSubjectPublicKeyInfo([Convert]::FromBase64String((Get-Content ./ReleaseKey.txt -Raw)),[ref]$read)
$bytes = [IO.File]::ReadAllBytes((Resolve-Path ./SHA256.txt).Path)
$sig = [IO.File]::ReadAllBytes((Resolve-Path ./SHA256.txt.sig).Path)
if (!$key.VerifyData($bytes,$sig,[Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'Invalid signature' }
$key.Dispose()
$verified = 0
foreach ($line in ([Text.Encoding]::ASCII.GetString($bytes).TrimEnd() -split '\r?\n')) {
    if ($line -cnotmatch '^([a-f0-9]{64})  (Orbit-[a-zA-Z0-9.-]+)$') { throw 'Invalid manifest' }
    $name = $Matches[2]
    $digest = $Matches[1]
    if (Test-Path -LiteralPath $name -PathType Leaf) {
        if ((Get-FileHash -LiteralPath $name).Hash -ne $digest) { throw "Invalid file $name" }
        Write-Output "OK $name"
        $verified++
    }
}
if (!$verified) { throw 'No matching downloads' }
~~~

请确认要使用的具体文件名出现在 OK 列表中。

## 维护者

生产签名在受信任 Windows 设备的当前用户下进行。私钥由 DPAPI 用户级保护，位置为 %LOCALAPPDATA%\OrbitDPS-Signing\release-v1.dpapi。不要将私钥文件、口令或用户配置上传到仓库、发行页或 CI。请在更换系统或账号前做好独立的加密备份。仅复制 DPAPI 文件到新账号无法使用。

在项目根目录使用 PowerShell 7.4 或更新版运行以下脚本，将路径替换为离线存储设备的实际路径。按本机提示输入独立长口令并妥善保管，脚本不会覆盖已有文件。备份后请安全移除存储设备。不要将口令或备份发给任何人。

~~~powershell
./backup-signing-key.ps1 -Path 'X:\Orbit-release.p8'
~~~

换机后在有相同可信公钥的新仓库目录使用同一命令并追加 -Restore，按提示输入原口令。脚本会校验公钥，并在新系统中重新创建当前用户保护的密钥。

在干净目录依次运行 build-unified.ps1、build-linux.ps1、build-release.ps1，核查产物，最后运行 ./sign-release.ps1。必须同时上传四个包、SHA256.txt 和 SHA256.txt.sig，不能改写换行或重打包。CI 只生成测试密钥。分叉项目首次自行发布须更换 ReleaseFeed 中的仓库地址，在新的签名环境下移除自己的旧公钥占位后执行 ./sign-release.ps1 -Initialize 并重新编译。原版不会接受其他密钥签名的包。

丢失签名密钥会导致已发布客户端无法通过原信任链更新。如需轮换，应提前用原密钥签署包含新公钥的过渡版本。
