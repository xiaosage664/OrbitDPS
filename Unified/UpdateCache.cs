using System.Reflection;

namespace App;

internal sealed partial class UpdateStore
{
    string Previous => Path.Combine(Slots, "previous.txt");
    const string Inventory = ".orbit-files";
    static bool Link(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    static bool FileError(Exception e) => e is IOException or UnauthorizedAccessException or BadImageFormatException;
    static Version? Product(string dir)
    {
        try
        {
            if (Link(dir) || !File.Exists(Path.Combine(dir, "Orbit.exe")) ||
                Link(Path.Combine(dir, "Orbit.exe")) || Link(Path.Combine(dir, "Orbit.dll"))) return null;
            var a = AssemblyName.GetAssemblyName(Path.Combine(dir, "Orbit.dll"));
            return a.Name == "Orbit" && a.Version != null ? new Version(a.Version.ToString(3)) : null;
        }
        catch (Exception e) when (FileError(e)) { return null; }
    }

    FileStream Guard()
    {
        Directory.CreateDirectory(Slots);
        if (Link(root) || Link(Slots)) throw new IOException("更新目录不能是链接。");
        return new FileStream(Path.Combine(Slots, "install.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    string? Marker(string path)
    {
        if (!File.Exists(path) || Link(path) || new FileInfo(path).Length > 128) return null;
        string name = File.ReadAllText(path);
        return Slot(name, out _) ? name : null;
    }

    string? Fallback(string active)
    {
        if (!Slot(active, out var current)) return null;
        var original = Product(root);
        var old = Marker(Previous);
        if (old != null && Slot(old, out var prior) && prior < current &&
            (original == null || prior > original) && Product(Path.Combine(Slots, old)) == prior) return old;
        // v0.9.8 and v1.0.0 did not write previous.txt. Retain the newest complete older slot.
        if (old == null && original != null)
        {
            var best = original;
            string? result = null;
            foreach (var path in Directory.EnumerateDirectories(Slots))
            {
                var name = Path.GetFileName(path);
                if (Slot(name, out var v) && v > best && v < current && Product(path) == v)
                { result = name; best = v; }
            }
            return result;
        }
        return null; // The permanent launcher is itself the original installation.
    }

    public Version? RollbackVersion()
    {
        try
        {
            if (!Directory.Exists(Slots) || Link(Slots) || Marker(Active) is not string active ||
                !Slot(active, out var current) || current != ReleaseFeed.Current) return null;
            var old = Fallback(active);
            var target = Product(old == null ? root : Path.Combine(Slots, old));
            return target < current ? target : null;
        }
        catch (Exception e) when (FileError(e)) { return null; }
    }

    void ReplaceMarker(string path, string name)
    {
        var temp = Path.Combine(Slots, name + ".tmp");
        if (File.Exists(temp)) File.Delete(temp);
        using (var output = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            output.Write(name);
        File.Move(temp, path, true);
    }

    public void Rollback(Version expected)
    {
        using var guard = Guard();
        if (RollbackVersion() != expected) throw new IOException("更新状态已变化，请重新启动。");
        string? prior = Fallback(Marker(Active)!);
        if (prior == null) File.Delete(Active);
        else ReplaceMarker(Active, prior);
        File.Delete(Previous);
    }

    // Never recurse through links or delete arbitrary files in a user's portable directory.
    // Legacy updaters supplied no inventory, so use only matching base installation names.
    void RemoveSlot(string folder)
    {
        if (Link(folder) || !Slot(Path.GetFileName(folder), out var version) || Product(folder) != version) return;
        if (File.Exists(Path.Combine(folder, ".running")))
            using (File.Open(Path.Combine(folder, ".running"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        var list = Path.Combine(folder, Inventory);
        if (File.Exists(list) && Link(list)) return;
        var names = File.Exists(list) ? File.ReadAllLines(list).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        var files = new List<string>();
        var dirs = new List<string>();
        void Collect(string dir, int depth)
        {
            foreach (var f in Directory.EnumerateFileSystemEntries(dir))
            {
                if (Link(f)) continue;
                if (Directory.Exists(f))
                {
                    if (depth < 2) { Collect(f, depth + 1); dirs.Add(f); }
                    continue;
                }
                var relative = Path.GetRelativePath(folder, f);
                if (relative.Equals("server.txt", StringComparison.OrdinalIgnoreCase) || relative == Inventory) continue;
                if (relative == ".running") { files.Add(f); continue; }
                if (names?.Contains(relative) ?? File.Exists(Path.Combine(root, relative))) files.Add(f);
            }
        }
        Collect(folder, 0);
        // Check every owned file before deleting any part of an older, possibly running client.
        foreach (var file in files)
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        foreach (var file in files) File.Delete(file);
        File.Delete(list);
        foreach (var dir in dirs)
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    internal int Cleanup(bool uninstall = false)
    {
        if (!Directory.Exists(Slots)) return 0;
        using var guard = Guard();
        string? active = Marker(Active);
        if (!uninstall && File.Exists(Active) && active == null) return 0;
        var keep = new HashSet<string?>(StringComparer.OrdinalIgnoreCase);
        if (!uninstall)
        {
            if (active != null && (!Slot(active, out var v) || Product(Path.Combine(Slots, active)) != v)) return 0;
            keep.Add(active);
            if (active != null)
            {
                var previous = Fallback(active);
                if (previous != null && !File.Exists(Previous)) ReplaceMarker(Previous, previous);
                keep.Add(previous);
            }
            keep.Add(Marker(Previous));
            keep.Add(new DirectoryInfo(AppContext.BaseDirectory).Name);
        }
        int removed = 0;
        foreach (string entry in Directory.GetFileSystemEntries(Slots))
        {
            var key = Path.GetFileName(entry);
            if (keep.Contains(key)) continue;
            try
            {
                if (Link(entry)) continue;
                if (Directory.Exists(entry) && Slot(key, out _))
                {
                    RemoveSlot(entry);
                    if (!Directory.Exists(entry)) removed++;
                }
                else if (Path.GetExtension(key) is ".zip" or ".tmp" && Slot(Path.GetFileNameWithoutExtension(key), out _))
                    File.Delete(entry);
            }
            catch (Exception e) when (!uninstall && FileError(e)) { /* in use, retry next time */ }
        }
        if (uninstall) { File.Delete(Active); File.Delete(Previous); }
        return removed;
    }

    public IDisposable? RunningLease()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        if (dir.Parent?.Name != "OrbitUpdates" || !Slot(dir.Name, out _)) return null;
        try
        {
            return new FileStream(Path.Combine(dir.FullName, ".running"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (Exception e) when (FileError(e)) { return null; }
    }

    public async Task Maintain()
    {
        // The old launcher switches active.txt only after ContentRendered. Wait for its lock.
        for (int i = 0; i < 5; i++)
        {
            await Task.Delay(500);
            try { Cleanup(); return; }
            catch (Exception e) when (FileError(e)) { }
        }
    }
}
