using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace App;

internal sealed record ClientRelease(Version Version, long Size, string Hash)
{
    public string FileName => $"Orbit-Client-v{Version}-win-x64.zip";
    public string Url => $"{ReleaseFeed.Project}/releases/download/v{Version}/{FileName}";
}

internal sealed class ReleaseFeed(HttpClient http, byte[]? testKey = null)
{
    public const string Project = "https://github.com/xiaosage664/OrbitDPS";
    const string Api = "https://api.github.com/repos/xiaosage664/OrbitDPS/releases/latest";
    public static readonly Version Current = Version.Parse(typeof(ReleaseFeed).Assembly.GetName().Version!.ToString(3));
    public static readonly ReleaseFeed Official = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1024 * 1024 });

    static HttpRequestMessage Request(Uri url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"OrbitDPS/{Current}");
        return request;
    }

    internal static bool Stable(string? tag, out Version version)
    {
        version = new Version();
        if (tag is not { Length: >= 6 and <= 25 } || tag[0] != 'v' ||
            !Version.TryParse(tag[1..], out var v) || v.Build < 0 || v.Revision >= 0 || tag != "v" + v) return false;
        version = v;
        return true;
    }

    internal static ClientRelease? Parse(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        if (!Stable(root.GetProperty("tag_name").GetString(), out var v))
            throw new InvalidDataException("发布版本格式异常。");
        if (v <= current) return null;
        var release = new ClientRelease(v, 0, "");
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != release.FileName) continue;
            if (a.GetProperty("browser_download_url").GetString() != release.Url ||
                a.GetProperty("state").GetString() != "uploaded" ||
                !a.GetProperty("size").TryGetInt64(out long size) || size is <= 0 or > 256 * 1024 * 1024 ||
                !a.TryGetProperty("digest", out var digest) || digest.GetString() is not string hash ||
                !Regex.IsMatch(hash, @"\Asha256:[a-fA-F0-9]{64}\z"))
                throw new InvalidDataException("客户端包信息或 SHA-256 异常，已停止更新。");
            return release with { Size = size, Hash = hash[7..] };
        }
        throw new InvalidDataException("新版 Windows 客户端尚未就绪，请稍后再试。");
    }

    public async Task<ClientRelease?> Latest(CancellationToken token)
    {
        using var request = Request(new Uri(Api));
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new InvalidDataException("GitHub 暂时限制访问，请稍后重试。");
        response.EnsureSuccessStatusCode();
        var release = Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), Current);
        if (release == null) return null;
        var root = $"{Project}/releases/download/v{release.Version}/SHA256.txt";
        var files = await Task.WhenAll(Small(root, 4096, token), Small(root + ".sig", 64, token)).ConfigureAwait(false);
        Authenticate(release, files[0], files[1], testKey);
        verified = release;
        return release;
    }

    volatile ClientRelease? verified;

    internal static void Authenticate(ClientRelease release, byte[] manifest, byte[] signature, byte[]? key = null)
    {
        using var keyText = new StreamReader(typeof(ReleaseFeed).Assembly.GetManifestResourceStream("Orbit.ReleaseKey")!);
        using var signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(key ?? Convert.FromBase64String(keyText.ReadToEnd()), out _);
        if (signature.Length != 64 || !signer.VerifyData(manifest, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("更新签名无效，已停止更新。");
        var lines = System.Text.Encoding.ASCII.GetString(manifest).Split('\n').Select(x => x.TrimEnd('\r'))
            .Where(x => x.EndsWith("  " + release.FileName, StringComparison.Ordinal)).ToArray();
        if (lines.Length != 1 || lines[0] != release.Hash.ToLowerInvariant() + "  " + release.FileName)
            throw new InvalidDataException("更新版本或摘要与签名清单不符。");
    }

    async Task<byte[]> Small(string url, int limit, CancellationToken token)
    {
        using var response = await Open(new Uri(url), token).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var bytes = new byte[limit+1];
        int n = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
        if (n == 0 || n > limit) throw new InvalidDataException("更新签名文件大小异常。");
        return bytes[..n];
    }

    async Task<HttpResponseMessage> Open(Uri url, CancellationToken token)
    {
        for (int hop = 0; hop < 4; hop++)
        {
            using var request = Request(url);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is Uri next)
            {
                response.Dispose();
                url = new Uri(url, next);
                if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo != "" ||
                    url.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("更新下载地址不受信任。");
                continue;
            }
            if (response.StatusCode == HttpStatusCode.OK) return response;
            response.Dispose();
            throw new InvalidDataException("更新文件或签名不可用，请稍后再试。");
        }
        throw new InvalidDataException("下载跳转异常。");
    }

    public async Task Download(ClientRelease release, string target, IProgress<int> progress, CancellationToken token)
    {
        if (release != verified) throw new InvalidDataException("请先验证更新签名。");
        using var response = await Open(new Uri(release.Url), token).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        int last = -1;
        while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) is int count && count > 0)
        {
            total += count;
            if (total > release.Size) throw new InvalidDataException("下载超过预期大小。");
            hash.AppendData(buffer, 0, count);
            await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            int percent = (int)(100 * total / release.Size);
            if (last != percent) progress.Report(last = percent);
        }
        if (total != release.Size || !release.Hash.Equals(Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包校验失败，已保留当前版本。");
    }

    // Only install files under the exact Windows client subtree, never root scripts or server configuration.
    internal static void Extract(string zip, string folder, Version version, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(zip);
        string prefix = $"Orbit-{version}/Client/";
        long remaining = 600 * 1024 * 1024;
        if (archive.Entries.Count > 4096) throw new InvalidDataException("更新包文件数异常。");
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var path = entry.FullName[prefix.Length..];
            if (path.EndsWith('/') || path.Equals("server.txt", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = path.Split('/');
            if (parts.Length > 3 || parts.Any(p => !Regex.IsMatch(p, @"\A[a-zA-Z0-9_+.-]+\z") || p.EndsWith('.')) ||
                (remaining -= entry.Length) < 0)
                throw new InvalidDataException("更新包路径或大小异常。");
            string destination = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination);
        }
        if (!File.Exists(Path.Combine(folder, "Orbit.exe")) ||
            AssemblyName.GetAssemblyName(Path.Combine(folder, "Orbit.dll")).Version?.ToString(3) != version.ToString())
            throw new InvalidDataException("客户端版本与发布信息不匹配。");
    }
}
