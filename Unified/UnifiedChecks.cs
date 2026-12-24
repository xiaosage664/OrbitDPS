using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Fleet;

namespace App;

public partial class MainWindow
{
    void RunUnifiedTest(Application app, string serverPath, string output)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var report = new List<string>();
            var windows = new[] { this, new MainWindow(), new MainWindow(), new MainWindow() };
            var folder = Directory.CreateTempSubdirectory("OrbitUnified-");
            Process? service = null;
            void Check(bool passed, string text)
            {
                if (!passed) throw new InvalidOperationException(text + " / " + string.Join(", ", windows.Select(w => w.Status.Text)));
                report.Add("PASS " + text);
            }
            async Task Until(Func<bool> condition, string text)
            {
                var deadline = Environment.TickCount64 + 10000;
                while (!condition() && Environment.TickCount64 < deadline) await Task.Delay(60);
                Check(condition(), text);
            }
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                async Task<int> StartServer(int requested)
                {
                    var start = new ProcessStartInfo(Path.GetFullPath(serverPath))
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                        ArgumentList = { "--port", requested.ToString(), "--data", Path.Combine(folder.FullName, "server") }
                    };
                    service = Process.Start(start)!;
                    var line = await service.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    if (line?.StartsWith("ORBIT_READY http://127.0.0.1:") != true) throw new IOException("No local test service: " + line);
                    return new Uri(line.Split(' ')[1]).Port;
                }
                int port = await StartServer(0);
                async Task Crash()
                {
                    service!.Kill();
                    await service.WaitForExitAsync();
                    service.Dispose();
                    service = null;
                    await Until(() => windows.All(w => w.clients.Values.All(c => !c.Connected)), "connections interrupted without losing room identity");
                }
                var a = windows[0]; var b = windows[1]; var guest = windows[2]; var peer = windows[3];
                foreach (var w in windows)
                {
                    w.servicePort = port;
                    w.local = folder.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
                }
                Check(!a.Topmost && a.WindowPin.Content.ToString() == "置顶", "window starts unpinned");
                Click(a.WindowPin);
                Check(a.Topmost, "manual window pin");
                Click(a.WindowPin);
                Check(!a.Topmost, "manual window unpin");
                a.clients["offline"] = new Client("offline", Token()) { View = new Board(1, Phase.Ready, 0, [], 900) };
                a.clients["live"] = new Client("live", Token()) { Connected = true, View = new Board(2, Phase.Running, 1, [], 2) };
                Check(a.CurrentView()?.Round == 2, "offline pre-restart frame cannot mask live board");
                a.clients.Clear();
                string[] names = ["Nova", "Vega", "Nova", "Orion", "Orion"];
                MainWindow[] players = [a, a, b, guest, peer];
                string FileFor(int i) => Path.Combine(players[i].local, $"20261223_{i}.txt");
                void HitAt(int i, int damage)
                {
                    var kind = i % 2 == 0 ? "对 目标 - 鱼雷 - 命中" : "to Example - Laser - Hits";
                    File.AppendAllText(FileFor(i), $"[ {DateTime.UtcNow:yyyy.MM.dd HH:mm:ss} ] (combat) {damage} {kind}\n");
                }
                for (int i = 0; i < names.Length; i++)
                {
                    var pilot = new Pilot(names[i], FileFor(i));
                    File.WriteAllText(pilot.File, (i % 2 == 0 ? "收听者: " : "Listener: ") + pilot.Name + "\n");
                    players[i].Pilots.Items.Add(pilot);
                    players[i].Pilots.SelectedItems.Add(pilot);
                }
                var testRoot = Path.Combine(folder.FullName, "public-test");
                var defaults = Path.Combine(folder.FullName, "server.txt");
                var remoteWindow = new MainWindow { local = testRoot };
                try
                {
                    remoteWindow.ConfigurePublic(defaults);
                    var migratedRoot = Path.Combine(folder.FullName, "migration");
                    Directory.CreateDirectory(Path.Combine(migratedRoot, "Public"));
                    File.WriteAllText(Path.Combine(migratedRoot, "Public", "server-domain-0.9.7.txt"), "saved.example.org");
                    var migrated = new MainWindow { local=migratedRoot };
                    try
                    {
                        migrated.ConfigurePublic(defaults);
                        Check(migrated.actions.Domain.Text=="saved.example.org","legacy saved domain is retained");
                    }
                    finally { migrated.timer.Stop(); migrated.tray.Dispose(); }
                    var editor = remoteWindow.actions;
                    Check(!remoteWindow.ApplyHost() && remoteWindow.remote == null, "missing domain blocks public connection");
                    editor.Domain.Text = " https://ORBIT.INTERNAL/ ";
                    Click(editor.SaveHost);
                    Check(editor.Domain.Text == "orbit.internal" && File.ReadAllText(remoteWindow.DomainFile) == "orbit.internal",
                        "manual HTTPS domain normalized and saved");
                    var original = remoteWindow.local;
                    var firstAgent = remoteWindow.agent;
                    foreach (var bad in new[] { "", "http://orbit.internal", "orbit.internal/path", "127.0.0.1", "orbit.internal:443", "https://user@orbit.internal" })
                    {
                        editor.Domain.Text = bad;
                        Check(!remoteWindow.ApplyHost() && remoteWindow.local == original && File.ReadAllText(remoteWindow.DomainFile) == "orbit.internal",
                            "invalid domain rejected " + bad);
                    }
                    remoteWindow.AutoSave.IsChecked = false;
                    remoteWindow.BackgroundLevel.Value = 0.6;
                    editor.Domain.Text = "rooms.example.org";
                    Click(editor.SaveHost);
                    Check(remoteWindow.local == Path.Combine(testRoot, "Public", "rooms.example.org") && firstAgent != remoteWindow.agent,
                        "domain switch isolates identity and recovery folder");
                    File.WriteAllText(defaults, "default.example.org");
                    var fresh = new MainWindow { local = Path.Combine(folder.FullName, "first-run") };
                    try
                    {
                        fresh.ConfigurePublic(defaults);
                        Check(fresh.actions.Domain.Text == "default.example.org" && !File.Exists(fresh.DomainFile),
                            "bundled domain prefilled on first launch");
                        fresh.actions.Domain.Text = "other.example.org";
                        await fresh.Enter(true);
                        Check(File.ReadAllText(fresh.DomainFile) == "other.example.org" && fresh.clients.Count == 0,
                            "create applies edited domain before pilot validation");
                    }
                    finally { fresh.timer.Stop(); fresh.tray.Dispose(); }
                    var again = new MainWindow { local = testRoot };
                    try
                    {
                        again.ConfigurePublic(defaults);
                        Check(again.Endpoint.Host == "rooms.example.org", "saved domain restored before bundled default");
                    }
                    finally { again.timer.Stop(); again.tray.Dispose(); }
                    editor.Domain.Text = "orbit.internal";
                    Click(editor.SaveHost);
                    Check(remoteWindow.AutoSave.IsChecked == false && remoteWindow.BackgroundLevel.Value == 0.6,
                        "switching domains retains unsaved display and privacy settings");
                    remoteWindow.Save(output + "-public.png");
                    Check(remoteWindow.AutomaticUpdates.IsChecked == true && a.UpdatePanel.Visibility == Visibility.Collapsed,
                        "public updates on by default / local mode offline");
                    remoteWindow.available = new ClientRelease(new Version(0,9,9), 75000000, "");
                    remoteWindow.clients.Add("sim", new Client("sim", Token()));
                    Click(remoteWindow.UpdateAction);
                    Check(remoteWindow.download == null && remoteWindow.UpdateNote.Text.Contains("离开房间"), "no install in room");
                    remoteWindow.clients.Clear();
                    remoteWindow.available = null;
                    remoteWindow.UpdateNote.Text = "通过 GitHub 检查正式版，仅手动安装。";
                    remoteWindow.Settings.Visibility = Visibility.Visible;
                    remoteWindow.Save(output + "-updates.png");
                    remoteWindow.Settings.Visibility = Visibility.Collapsed;
                    remoteWindow.diagnose = (target, reportText) =>
                    {
                        Check(target.Host == "orbit.internal", "diagnostics targets edited domain");
                        return RoomSession.Diagnose(new Uri($"https://127.0.0.1:{port}/"), reportText);
                    };
                    Click(remoteWindow.actions.Check);
                    await Until(() => remoteWindow.actions.Check.IsEnabled && remoteWindow.actions.Details.Text.Contains("×  TLS"),
                        "diagnostics button displays TLS failure on a plaintext loopback service");
                    remoteWindow.Save(output + "-diagnostic.png");
                    Check(remoteWindow.Edition.Text == "公网版" && remoteWindow.Endpoint.AbsoluteUri == "https://orbit.internal/"
                        && remoteWindow.actions.Check.Visibility == Visibility.Visible, "dedicated public lobby and pinned HTTPS endpoint");
                }
                finally { remoteWindow.timer.Stop(); remoteWindow.tray.Dispose(); }
                guest.Link.Text = "wss://example.invalid/fleet#" + new string('A',48);
                await guest.Enter(false);
                Check(!guest.Hosting && guest.clients.Count == 0 && guest.Panel.Visibility != Visibility.Visible, "nonlocal invite blocked");
                Click(a.actions.Create); Click(b.actions.Create);
                await Until(() => a.Hosting && b.Hosting && !a.busy && !b.busy, "two independent create buttons");
                string inviteA = "", inviteB = "";
                a.writeClipboard = text => inviteA = text;
                b.writeClipboard = text => inviteB = text;
                Click(a.admin.Copy); Click(b.admin.Copy);
                Check(inviteA == a.owner!.InviteUri.AbsoluteUri && inviteB == b.owner!.InviteUri.AbsoluteUri &&
                      inviteA != inviteB, "copy buttons export distinct player links only");
                guest.Link.Text = inviteA;
                peer.Link.Text = inviteB;
                Click(guest.JoinButton); Click(peer.JoinButton);
                await Until(() => windows.All(w => !w.busy && w.last?.Rows.Length == (w == a || w == guest ? 3 : 2)), "four windows / five seats / two rooms");
                Check(a.ControlSlot.Content == a.admin && b.ControlSlot.Content == b.admin &&
                    guest.ControlSlot.Content == null && peer.ControlSlot.Content == null &&
                    !await guest.Command("start"), "guest has no host controls");
                Click(a.admin.Go);
                await Until(() => guest.last?.State == Phase.Running && peer.last?.State == Phase.Ready, "start A without B");
                Click(b.admin.Go);
                await Until(() => peer.last?.State == Phase.Running, "start B");
                for (int i = 0; i < names.Length; i++) HitAt(i, (i + 1) * 900);
                await Until(() => a.last?.Rows.Sum(r => r.Total) == 6300 && guest.last?.Rows.Sum(r => r.Total) == 6300 &&
                    b.last?.Rows.Sum(r => r.Total) == 7200 && peer.last?.Rows.Sum(r => r.Total) == 7200, "same pilot names, Chinese and English logs, isolated totals");
                a.Save(output + "-owner.png"); guest.Save(output + "-guest.png");
                await Task.Delay(1050);
                Click(a.admin.Go);
                await Until(() => guest.last?.State == Phase.Paused, "owner pauses A");
                HitAt(3, 999); HitAt(4, 111);
                await Until(() => b.last?.Rows.Sum(r => r.Total) == 7311 && a.last?.Rows.Sum(r => r.Total) == 6300, "B keeps scoring");
                var frozen = guest.last!.Seconds;
                await Crash();
                HitAt(3, 800);
                HitAt(4, 200);
                await Task.Delay(1100);
                await StartServer(port);
                await Until(() => windows.All(w => w.clients.Values.All(c => c.Connected))
                    && peer.last?.Rows.Sum(r => r.Total) == 7511, "automatic reconnect and queued damage after server crash");
                Check(a.Hosting && b.Hosting && guest.last!.State == Phase.Paused && guest.last.Seconds == frozen &&
                    guest.last.Rows.Sum(r => r.Total) == 6300, "pause, clock, permissions, totals and isolation restored");
                Click(a.admin.Go);
                await Until(() => guest.last?.State == Phase.Running, "resume A");
                Check(await a.Command("rotate") && a.owner.InviteUri.AbsoluteUri != inviteA, "rotate invite");
                await guest.Clear();
                guest.Link.Text = inviteA;
                await guest.Enter(false);
                Check(guest.Panel.Visibility != Visibility.Visible && guest.clients.Count == 0, "stale invite stays in lobby");
                guest.Link.Text = a.owner.InviteUri.AbsoluteUri;
                await guest.Enter(false);
                Check(guest.last?.Rows.Sum(r => r.Total) == 6300, "renewed invite rejoins, paused hit ignored");
                var stale = a.owner;
                Check(!await a.Command("transfer", "Nova") && !await a.Command("kick", "Vega"), "reject self transfer and kick");
                await a.Detach();
                a.timer.Stop();
                a.tray.Dispose();
                var replacement = new MainWindow { local = a.local, servicePort = port };
                foreach (Pilot item in a.Pilots.Items) replacement.Pilots.Items.Add(item);
                windows[0] = a = replacement;
                a.RefreshRecovery();
                a.Save(output + "-recovery.png");
                HitAt(3, 700);
                await Until(() => guest.last?.Rows.Sum(r => r.Total) == 7000, "guest scores without owner");
                await Crash();
                await StartServer(port);
                await Until(() => guest.clients.Values.All(c => c.Connected), "guest reconnects with owner absent");
                Check(a.actions.Saved.Items.Count == 1, "protected owner record found");
                Click(a.actions.Recover);
                await Until(() => !a.busy && a.Hosting, "new window recovers through lobby button");
                Check(a.Hosting && a.owner!.Id == stale.Id && a.last?.Rows.Sum(r => r.Total) == 7000, "restore owner and two pilots from disk");
                Check(await a.Command("end"), "finish A");
                await Until(() => guest.last?.State == Phase.Ended, "guest sees final board");
                Check(await a.Command("reset"), "new round");
                await Until(() => guest.last?.Round == 2 && peer.last?.Round == 1, "reset isolated");
                Check(guest.clients.Values.All(c => c.SupportsHints && !c.PendingOwner), "negotiated transfer notifications");
                guest.nextSync = Environment.TickCount64 + 60000;
                Check(await a.Command("transfer", "Orion") && !a.Hosting, "transfer and demote");
                try { await stale.Control("close"); Check(false, "old key unexpectedly worked"); }
                catch (RoomSession.Revoked) { Check(true, "old key revoked"); }
                await Until(() => guest.Hosting && guest.HealthSlot.Content == guest.manage, "guest promoted");
                var before = guest.owner!.InviteUri;
                Check(await guest.Command("kick", "Nova") && guest.owner.InviteUri.Fragment != before.Fragment, "kick rotates invite");
                await Until(() => a.clients.Count == 0 && !a.busy && guest.last?.Rows.Count(r => r.Online) == 1, "entire removed client offline");
                await Crash();
                await StartServer(port);
                await Until(() => guest.clients.Values.All(c => c.Connected) && peer.clients.Values.All(c => c.Connected), "reconnect after transfer and kick");
                Check(guest.Hosting && await guest.Command("start") && guest.last?.Round == 2, "new owner controls restored round");
                try { await stale.Control("close"); Check(false, "old key survived restart"); }
                catch (RoomSession.Revoked) { Check(true, "old key remains revoked after restart"); }
                a.Link.Text = guest.owner.InviteUri.AbsoluteUri;
                await a.Enter(false);
                Check(a.clients.Count == 0 && peer.last?.State == Phase.Running, "kick persists with fresh link and B unaffected");
                await guest.Clear();
                await b.Clear();
                await Until(() => peer.Panel.Visibility != Visibility.Visible && !peer.busy, "second room closed");
                guest.ConfigureDemo("left"); peer.ConfigureDemo("right");
                guest.LoadDemo(); peer.LoadDemo();
                guest.Save(output + "-demo.png");
                await guest.Enter(true);
                peer.Link.Text = guest.owner!.InviteUri.AbsoluteUri;
                await peer.Enter(false);
                await guest.Command("start");
                await Until(() => peer.last?.Rows.Length == 2 && peer.last.Rows.All(r => r.Total > 0), "former guest creates a room, demo pilots score without EVE");
                await Until(() => guest.last?.Rows.All(r => r.Repairs > 0) == true && guest.clients.Values.All(c => c.CurrentLatency >= 0), "repair and latency visible");
                Click(guest.RepairTab);
                Check(guest.repairs && guest.Sum.Content.ToString()!.Contains("维修") && guest.Total.Text == guest.last!.Rows.Sum(r => r.RecentRepairs / 30d).ToString("N0"), "main RPS");
                guest.Save(output + "-repair.png");
                guest.SetCompact(true);
                guest.Save(output + "-repair-mini.png");
                Click(guest.MiniMetric);
                Check(!guest.repairs && guest.MiniMetricLabel.Text.Contains("DPS"), "compact return DPS");
                guest.SetCompact(false);
                await guest.Clear();
                await Until(() => peer.Panel.Visibility != Visibility.Visible && !peer.busy, "demo clean shutdown");
            }
            catch (Exception ex) { report.Add("FAIL " + ex); Environment.ExitCode = 1; }
            finally
            {
                foreach (var w in windows) { w.owner = null; w.Unlock(); w.timer.Stop(); w.cts?.Cancel(); w.tray.Dispose(); }
                if (service is { HasExited: false }) { service.Kill(); await service.WaitForExitAsync(); }
                service?.Dispose();
                File.WriteAllLines(output + "-unified.txt", report);
                // Windows may release the temporary SQLite lock slightly after process exit.
                for (int attempt = 0; folder.Exists; attempt++)
                {
                    try { folder.Delete(true); break; }
                    catch (IOException) when (attempt < 12) { await Task.Delay(150); folder.Refresh(); }
                }
                app.Shutdown();
            }
        };
        app.Run();
    }
}
