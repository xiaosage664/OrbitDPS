using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Fleet;

namespace App;

public partial class Management { public Management() => InitializeComponent(); }

public partial class MainWindow
{
    readonly Management manage = new();
    static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    string agent = Token();
    bool syncing;
    long nextSync, nextHint;
    sealed record SavedRoom(string Id, string Origin, string Key, string Agent, Dictionary<string,string> Pilots)
    {
        public override string ToString() => $"{Id[..8]}   ·   {string.Join(", ", Pilots.Keys)}";
    }
    SavedRoom? restoring;
    Mutex? marker;
    string Folder => Path.Combine(local, "Recovery");
    string FileForRoom(string id) => Path.Combine(Folder, id + ".dpapi");
    static string Marker(string id) => "OrbitOwner-" + id;
    void Unlock() { marker?.Dispose(); marker = null; }
    bool Reserve(string id)
    {
        var handle = new Mutex(false, Marker(id), out bool created);
        if (!created) { handle.Dispose(); return false; }
        marker = handle;
        return true;
    }
    void Backup()
    {
        manage.Detach.IsEnabled = true;
        var session = owner!;
        if (marker == null && !Reserve(session.Id)) throw new InvalidOperationException("其他窗口已接管。");
        var record = new SavedRoom(session.Id, Endpoint.AbsoluteUri, session.OwnerKey, agent,
            mine.ToDictionary(n => n, n => ids[Endpoint.Host + "|" + n]));
        Directory.CreateDirectory(Folder);
        var path = FileForRoom(session.Id);
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(record), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }
    void Forget()
    {
        var session = owner;
        owner = null;
        if (session != null) DeleteRecord(session.Id);
        Unlock();
    }
    void DeleteRecord(string id)
    {
        try { File.Delete(FileForRoom(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notify("无法清除失效的恢复记录。"); }
    }
    static bool ValidKey(string? key) => key is { Length: 48 } && key.All(char.IsAsciiHexDigit);
    void RefreshRecovery()
    {
        actions.Saved.Items.Clear();
        actions.RestoreBar.Visibility = Visibility.Collapsed;
        if (publicRoot != null && (remote == null || actions.Domain.Text != remote.Host)) return;
        try
        {
            if (Directory.Exists(Folder))
            foreach (var path in Directory.GetFiles(Folder, "*.dpapi").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(24)) { File.Delete(path); continue; }
                    if (new FileInfo(path).Length > 262144) continue;
                    var data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                    var saved = JsonSerializer.Deserialize<SavedRoom>(data);
                    if (saved == null || saved.Origin != Endpoint.AbsoluteUri || !Guid.TryParseExact(saved.Id, "N", out _)
                        || saved.Id != Path.GetFileNameWithoutExtension(path)
                        || !ValidKey(saved.Key) || !ValidKey(saved.Agent) || saved.Pilots is not { Count: > 0 and <= 256 }
                        || saved.Pilots.Any(p => p.Key.Length is 0 or > 48 || !ValidKey(p.Value))) continue;
                    if (Mutex.TryOpenExisting(Marker(saved.Id), out var active)) { active.Dispose(); continue; }
                    actions.Saved.Items.Add(saved);
                }
                catch (Exception ex) when (ex is CryptographicException or IOException or JsonException or UnauthorizedAccessException) { continue; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = "恢复目录无法读取。"; }
        actions.RestoreBar.Visibility = actions.Saved.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        actions.Saved.SelectedIndex = 0;
    }
    async Task Recover()
    {
        if (busy || !actions.Check.IsEnabled || actions.Saved.SelectedItem is not SavedRoom saved || saved.Origin != Endpoint.AbsoluteUri) return;
        if (!Reserve(saved.Id)) { RefreshRecovery(); return; }
        restoring = saved;
        try
        {
            if (demo) { demoName = saved.Pilots.Keys.First(); LoadDemo(); }
            Pilots.SelectedItems.Clear();
            foreach (Pilot p in Pilots.Items)
                if (saved.Pilots.ContainsKey(p.Name)) Pilots.SelectedItems.Add(p);
            if (Pilots.SelectedItems.Count == 0) { Status.Text = "请先加载原房主的角色日志。"; return; }
            agent = saved.Agent;
            foreach (var (name, id) in saved.Pilots) ids[Endpoint.Host + "|" + name] = id;
            await Enter(true);
        }
        finally
        {
            restoring = null;
            if (!Hosting) { Unlock(); agent = Token(); RefreshRecovery(); }
        }
    }
    async Task Detach()
    {
        busy = true;
        owner = null;
        Unlock();
        agent = Token();
        await Clear();
        Status.Text = "空房或离线席位保留 5 分钟 · 房主恢复上限 10 分钟。";
        busy = false;
    }
    void UpdateRole()
    {
        Edition.Text = Hosting ? "房主" : "队员";
        ControlSlot.Content = Hosting ? admin : null;
        HealthSlot.Content = Hosting ? manage : null;
        manage.Targets.ItemsSource = null;
        manage.Transfer.IsEnabled = manage.RemovePilot.IsEnabled = false;
    }
    async Task Moderate(string action)
    {
        if (manage.Targets.SelectedItem is not string name || busy || commandBusy) return;
        string prompt = action == "kick" ? $"移除 {name} 所在客户端的全部角色，并更换邀请？"
            : $"将房主权限转让给 {name} 所在客户端？你将成为普通队员。";
        if (Confirm(prompt)) await Command(action, name);
    }
    async void SyncRole()
    {
        if (owner != null && last != null && !manage.Targets.IsDropDownOpen)
        {
            var names = last.Rows.Where(r => r.Online && !mine.Contains(r.Name)).Select(r => r.Name).ToArray();
            if (!names.SequenceEqual(manage.Targets.Items.Cast<string>()))
            {
                var current = manage.Targets.SelectedItem;
                manage.Targets.ItemsSource = names;
                manage.Targets.SelectedItem = current;
            }
            manage.Transfer.IsEnabled = manage.RemovePilot.IsEnabled = manage.Targets.SelectedItem != null;
        }
        if (syncing || !clients.Values.Any(c => c.Connected)) return;
        long now = Environment.TickCount64;
        bool hinted = owner == null && clients.Values.Any(c => c.Connected && c.PendingOwner);
        if (now < nextSync && (!hinted || now < nextHint)) return;
        var session = owner;
        var source = cts;
        syncing = true;
        nextHint = now + 1500;
        nextSync = now + (session != null ? 3000 : Client.ClaimDelay(clients.Values.Any(c => c.Connected && c.SupportsHints)));
        try
        {
            if (session != null) await session.Control("status");
            else if (await RoomSession.Claim(Endpoint, agent) is { } ticket && source == cts
                && source is { IsCancellationRequested: false } && clients.Count > 0 && !busy && !Hosting)
            {
                owner = ticket;
                nextSync = 0;
                UpdateRole();
                Backup();
                Notify("已接任房主。");
            }
        }
        catch (RoomSession.Revoked) when (session != null && session == owner && !busy && !commandBusy)
        {
            Forget();
            UpdateRole();
            Notify("房主权限已失效。");
        }
        catch (InvalidOperationException ex) { if (source == cts && session == owner && !commandBusy && !busy && clients.Count > 0) Notify(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { Notify("无法保存恢复凭证，请勿暂离。"); manage.Detach.IsEnabled = false; }
        finally { syncing = false; }
    }
}
