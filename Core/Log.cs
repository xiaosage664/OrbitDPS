using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace Fleet;

public record Hit(long Time, int Damage) { public int Repair { get; init; } }
public static class Log
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "EVE", "logs", "Gamelogs");
    static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);
    static readonly Regex Amount = new(@"^([\d,]+)\s+(?:to|对|對)\s+.+?\s+-\s+.+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // CCP SDE 3857798: published category 6 hulls, English and Simplified Chinese.
    static readonly Lazy<HashSet<string>> Ships = new(() =>
    {
        using var rd = new StreamReader(typeof(Log).Assembly.GetManifestResourceStream("Fleet.ShipNames.txt")!);
        return rd.ReadToEnd().Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
    });
    static readonly Regex RepairTo = new(
        @"^([\d,]+)\s*(?:远程(?:护盾回充增量|装甲维修量|结构维修量)至|remote (?:shield (?:boosted|boost)|(?:armor|hull|structure) repaired) to\s+)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static bool ShipTarget(string text, string? listener)
    {
        // Only the target's hull field counts. Never match a ship name in pilot, corp or module text.
        int module = text.LastIndexOf(" - ", StringComparison.Ordinal);
        if (module < 1) return false;
        string target = text[..module].Trim();
        int sep = target.LastIndexOf(" - ", StringComparison.Ordinal);
        string pilot, hull;
        if (sep > 0)
        {
            pilot = target[..sep];
            hull = target[(sep+3)..].Split('[')[0].Trim().TrimEnd('*').Trim();
        }
        else
        {
            var m = Regex.Match(target, @"^(.+?)\s*\(([^()]+)\)\s*(?:\[[^\]]*\]\s*)*$");
            if (!m.Success) return false;
            pilot = m.Groups[1].Value;
            hull = m.Groups[2].Value.Trim();
        }
        return !string.Equals(pilot.Split('[')[0].Trim(), listener, StringComparison.OrdinalIgnoreCase)
            && Ships.Value.Contains(hull);
    }
    public static Hit? Parse(string line, out bool unknown, string? listener = null)
    {
        unknown = false;
        if (line.Length > 8192) { unknown = true; return null; }
        if (line.Length < 30 || !line.StartsWith("[ ")) return null;
        int i = line.IndexOf("(combat)", StringComparison.OrdinalIgnoreCase);
        if (i != 24) return null;
        var raw = line[(i + 8)..].TrimStart();
        var plain = Tags.Replace(raw, "").Trim();
        var repair = RepairTo.Match(plain);
        if (repair.Success)
        {
            if (!ShipTarget(repair.Groups[2].Value, listener)) return null;
            if (int.TryParse(repair.Groups[1].Value.Replace(",", ""), out int hp) && hp > 0 &&
                DateTimeOffset.TryParseExact(line.AsSpan(2, 19), "yyyy.MM.dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                return new(when.ToUnixTimeSeconds(), 0) { Repair = hp };
            unknown = true;
            return null;
        }
        bool cyan = raw.StartsWith("<color=0xff00ffff>", StringComparison.OrdinalIgnoreCase);
        var m = Amount.Match(plain);
        if (!m.Success || (raw.StartsWith("<color=", StringComparison.OrdinalIgnoreCase) && !cyan))
        {
            unknown = cyan; return null;
        }
        if (!cyan && !Regex.IsMatch(plain, @" - (hits|grazes|glances off|penetrates|smashes|wrecks|命中|擦过|穿透|重击|致命一击|击穿)$", RegexOptions.IgnoreCase)) return null;
        if (!DateTimeOffset.TryParseExact(line.AsSpan(2, 19), "yyyy.MM.dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
          || !int.TryParse(m.Groups[1].Value.Replace(",", ""), out int n) || n <= 0) { unknown = true; return null; }
        return new(t.ToUnixTimeSeconds(), n);
    }
    public static FileStream Open(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    public static string Name(string file)
    {
        using var stream = new StreamReader(Open(file), Encoding.UTF8, true);
        var header = new char[8192];
        using var rd = new StringReader(new string(header, 0, stream.ReadBlock(header, 0, header.Length)));
        for (int i = 0; i < 6 && rd.ReadLine() is string line; i++)
        {
            var m = Regex.Match(line, @"^\s*(?:Listener|收听者|收聽者|监听者)\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                var value = m.Groups[1].Value.Trim();
                return value.Length <= 48 && !value.Any(char.IsControl) ? value : "";
            }
        }
        return "";
    }
    public static IEnumerable<(string name, string file)> Recent(string dir)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new DirectoryInfo(dir).GetFiles("*.txt").OrderByDescending(x => x.LastWriteTimeUtc).Take(120))
        {
            string n;
            try { n = Name(f.FullName); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (n != "" && seen.Add(n)) yield return (n, f.FullName);
        }
    }
}
// Share directory scans across characters in a single session.
public sealed class LogRotation
{
    readonly Dictionary<string, (long Until, FileInfo[] Files)> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly DateTime since = DateTime.UtcNow;
    public FileInfo? Latest(string dir, string current, string name, DateTime after)
    {
        FileInfo[] files;
        lock (cache)
        {
            if (!cache.TryGetValue(dir, out var entry) || entry.Until < Environment.TickCount64)
            {
                files = new DirectoryInfo(dir).EnumerateFiles("*.txt")
                    .Where(f => f.CreationTimeUtc >= since)
                    .OrderByDescending(f => f.CreationTimeUtc).ToArray();
                cache[dir] = (Environment.TickCount64 + 1250, files);
            }
            else files = entry.Files;
        }
        foreach (var f in files)
        {
            if (f.CreationTimeUtc <= after) break;
            if (string.Equals(f.FullName, current, StringComparison.OrdinalIgnoreCase)) continue;
            try { if (string.Equals(Log.Name(f.FullName), name, StringComparison.OrdinalIgnoreCase)) return f; }
            catch (IOException) { /* A newly created log may not be readable yet. */ }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }
}
public sealed class Tail(string file, string name, LogRotation? shared = null)
{
    readonly LogRotation rotation = shared ?? new();
    public int Unknown { get; private set; }
    public volatile bool WaitingForLog;
    public string FileName => file;
    public async Task Run(Action<Hit> send, CancellationToken token)
    {
        var dir = Path.GetDirectoryName(file)!;
        long offset = -1;
        try { offset = new FileInfo(file).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { WaitingForLog = true; }
        DateTime started = DateTime.UtcNow;
        int poll = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (poll++ % 10 == 9)
                {
                    var other = rotation.Latest(dir, file, name, started);
                    if (other != null) { file = other.FullName; started = other.CreationTimeUtc; offset = 0; }
                }
                using (var fs = Log.Open(file))
                {
                    long length = fs.Length;
                    if (offset < 0) offset = length;
                    if (length < offset) offset = 0;
                    fs.Position = offset;
                    byte[] data = new byte[Math.Min(262144, length - offset)];
                    int size = fs.Read(data), start = 0;
                    for (int j = 0; j < size; j++)
                    {
                        if (data[j] != 10) continue;
                        var hit = Log.Parse(Encoding.UTF8.GetString(data, start, j - start), out bool bad, name);
                        if (hit != null) send(hit);
                        if (bad) Unknown++;
                        start = j + 1;
                    }
                    offset += start;
                    if (start == 0 && size == 262144) { offset += size; Unknown++; }
                }
                WaitingForLog = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the last complete line offset through transient locks and log rotation.
                WaitingForLog = true;
                poll = 9;
                await Task.Delay(500, token).ConfigureAwait(false);
                continue;
            }
            await Task.Delay(85, token).ConfigureAwait(false);
        }
    }
}
