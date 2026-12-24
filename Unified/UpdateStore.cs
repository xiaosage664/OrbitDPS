using System.Diagnostics;

namespace App;

// Keep the original Client directory as the permanent launcher and fallback.
// No running executable, configuration or history file is replaced.
internal sealed partial class UpdateStore(string root)
{
    const string ReadyKey = "ORBIT_UPDATE_READY";
    public static UpdateStore Installed()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        if (dir.Parent?.Name == "OrbitUpdates" && Slot(dir.Name, out _)) dir = dir.Parent.Parent!;
        return new UpdateStore(dir.FullName);
    }
    public string Defaults => Path.Combine(root, "server.txt");
    string Slots => Path.Combine(root, "OrbitUpdates");
    string Active => Path.Combine(Slots, "active.txt");

    static bool Slot(string value, out Version version)
    {
        version = new Version();
        var parts = value.Split('-');
        return parts.Length == 2 && Guid.TryParseExact(parts[1], "N", out _) && parts[1].Length == 32 &&
            ReleaseFeed.Stable(parts[0], out version);
    }

    internal Version? Selected(out string exe)
    {
        exe = "";
        if (!File.Exists(Active)) return null;
        var name = File.ReadAllText(Active);
        if (!Slot(name, out var version)) return null;
        exe = Path.Combine(Slots, name, "Orbit.exe");
        return version;
    }

    public bool Forward()
    {
        try
        {
            if (Selected(out string exe) <= ReleaseFeed.Current || !File.Exists(exe)) return false;
            return Process.Start(StartInfo(exe)) != null;
        }
        catch (Exception) { return false; }
    }

    static ProcessStartInfo StartInfo(string exe) => new(exe)
    {
        WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false, ArgumentList = { "--public" }
    };

    public static void SignalReady()
    {
        string? name = Environment.GetEnvironmentVariable(ReadyKey);
        Environment.SetEnvironmentVariable(ReadyKey, null);
        if (name?.StartsWith(@"Local\OrbitReady-", StringComparison.Ordinal) == true &&
            EventWaitHandle.TryOpenExisting(name, out var signal))
        {
            using (signal) signal.Set();
        }
    }

    internal static async Task<bool> Launch(string exe)
    {
        string name = @"Local\OrbitReady-" + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var start = StartInfo(exe);
        start.Environment[ReadyKey] = name;
        using var child = Process.Start(start)!;
        for (int i = 0; i < 200 && !child.HasExited; i++)
        {
            if (ready.WaitOne(0)) return true;
            await Task.Delay(100);
        }
        return false;
    }

    internal async Task Install(ReleaseFeed feed, ClientRelease release, IProgress<int> progress,
        CancellationToken token, Func<string,Task<bool>> launch)
    {
        using var guard = Guard();
        if (release.Version <= ReleaseFeed.Current || Selected(out _) >= release.Version)
            throw new InvalidDataException("已安装相同或更高版本，请重新启动。");
        var name = $"v{release.Version}-{Guid.NewGuid():N}";
        string folder = Path.Combine(Slots, name);
        string zip = folder + ".zip", marker = folder + ".tmp";
        bool committed = false;
        try
        {
            await feed.Download(release, zip, progress, token);
            progress.Report(101);
            await Task.Run(() => ReleaseFeed.Extract(zip, folder, release.Version, token), token);
            var inventory = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(folder, file)).ToArray();
            File.WriteAllLines(Path.Combine(folder, Inventory), inventory);
            File.WriteAllText(marker, name);
            token.ThrowIfCancellationRequested();
            if (!await launch(Path.Combine(folder, "Orbit.exe")))
                throw new InvalidDataException("未确认新版启动，已保留原启动入口。");
            if (Marker(Active) is string prior) ReplaceMarker(Previous, prior);
            else File.Delete(Previous);
            File.Move(marker, Active, true);
            committed = true;
        }
        finally
        {
            try { File.Delete(zip); File.Delete(marker); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!committed && Directory.Exists(folder))
            {
                try { Directory.Delete(folder, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
