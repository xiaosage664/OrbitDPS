using System;
using System.Windows;
using Button = System.Windows.Controls.Button;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Threading.Tasks;
using System.Linq;
using Fleet;
namespace App;

public partial class MainWindow
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--uninstall-updates"])
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            if (dir.Name != "Client" || dir.Parent == null || !File.Exists(Path.Combine(dir.Parent.FullName, "OrbitDPS.install")))
            { Environment.ExitCode = 2; return; }
            try { UpdateStore.Installed().Cleanup(uninstall: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Environment.ExitCode = 1; }
            return;
        }
        if (args is ["--public"] && UpdateStore.Installed().Forward()) return;
        using var lease = args is ["--public"] ? UpdateStore.Installed().RunningLease() : null;
        var app = new Application();
        var window = new MainWindow();
        if (args is ["--public"])
        {
            window.ConfigurePublic(UpdateStore.Installed().Defaults);
            window.ContentRendered += (_, _) => UpdateStore.SignalReady();
        }
        if (args is ["--demo", "left" or "right"]) window.ConfigureDemo(args[1]);
        if (args is ["--unified-check", var serverPath, var output])
        {
            window.RunUnifiedTest(app, serverPath, output);
            return;
        }
        if (args.Length == 2 && args[0] == "--preview")
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.Status.Text = "仅同步参战角色及伤害、维修统计 · 战绩保存在本机";
            foreach (var name in new[] { "Nova", "Orion", "Vega" })
            {
                var p = new Pilot(name, "20261223_1.txt");
                window.Pilots.Items.Add(p);
                if (name != "Orion") { window.Pilots.SelectedItems.Add(p); window.mine.Add(name); }
            }
            window.Save(args[1] + "-lobby.png");
            window.ShowBoard();
            var rows = new[] { "Orion", "Nova", "Arden", "Mira", "Vega", "Lyra", "Talon", "Iris", "Echo", "Hera" }
                .Select((name,i) => new Row(name, 945000 - (i*79200), 83550 - (i*7100), true)).ToArray();
            for (int t=0; t<450; t++)
            {
                double wave = Math.Min(1,t/30d) * (0.76 + 0.17*Math.Cos((450-t)/27d) + 0.07*Math.Cos((450-t)/7d));
                var samples = rows.Select((r,i) => r with { Recent=(long)(r.Recent*wave),
                    RecentRepairs=(long)(12000*(1+Math.Cos(t/19d+i/3d))) }).ToArray();
                window.trends.Observe(new Board(1,Phase.Running,t,samples),window.mine);
            }
            window.Render(new Board(1, Phase.Running, 450, rows));
            window.ToggleTrend(window,new());
            window.Save(args[1] + "-trend.png");
            window.ToggleTrend(window,new());
            window.Status.Text = "预览 · 模拟数据";
            window.Save(args[1] + "-board.png");
            window.Settings.Visibility = Visibility.Visible;
            window.Save(args[1] + "-settings.png");
            window.Settings.Visibility = Visibility.Collapsed;
            rows = [.. rows, new Row("North Star", 12345678, 6000, true), new Row("Rhea", 30000, 3000, true)];
            window.Render(new Board(1, Phase.Running, 450, rows));
            window.Save(args[1] + "-fleet.png");
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string FirstName() => (string)((Line)window.Rows.Children[0]).ToolTip;
            Click(window.Live);
            window.Render(window.last! with { Seconds = 451 });
            bool sorted = FirstName() == "Rhea" && (string)window.Live.Content == "实时 ↑";
            window.Save(args[1] + "-ascending.png");
            Click(window.Avg);
            sorted &= FirstName() == "North Star" && (string)window.Avg.Content == "平均 ↓";
            Click(window.Avg);
            sorted &= FirstName() == "Rhea" && (string)window.Avg.Content == "平均 ↑";
            window.FilterClick(window, new());
            sorted &= FirstName() == "Vega";
            window.SetCompact(true);
            var miniHeaders = window.compactHeader.Children.OfType<Button>().ToArray();
            sorted &= window.compactLines[0].PilotName == "Rhea";
            Click(miniHeaders[2]);
            sorted &= window.compactLines[0].PilotName == "North Star";
            Click(miniHeaders[2]);
            sorted &= window.compactLines[0].PilotName == "Rhea";
            window.Save(args[1] + "-compact-ascending.png");
            Click(window.MiniMetric);
            window.Render(window.last! with { Rows = rows.Select((r,i) => r with { Repairs = i + 1 }).ToArray() });
            sorted &= window.compactLines[0].PilotName == "Orion";
            window.SetCompact(false);
            sorted &= FirstName() == "Nova" && (string)window.Sum.Content == "累计维修 ↑";
            Click(window.DamageTab);
            Click(window.Live);
            window.Render(new Board(1, Phase.Running, 450, rows));
            window.SetCompact(true);
            window.Save(args[1] + "-compact.png");
            bool ok = window.Width == 306 && window.Height == 320 &&
                window.MiniTotal.Text == 17500.ToString("N0") &&
                window.compactLines.Count(x => x.Visibility == Visibility.Visible) == 10 &&
                window.compactLines[0].PilotName == "Orion" && window.compactLines[9].PilotName == "Hera";
            window.mine.Add("North Star");
            window.PinMine.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            window.Save(args[1] + "-pinned.png");
            ok &= window.compactLines.Count == 11 && window.PinnedRows.Children.Count == 3 &&
                window.compactLines.Take(4).Select(x => x.PilotName).SequenceEqual(["North Star","Nova","Vega","Orion"]) &&
                window.compactLines[0].RankText == "11" && window.compactLines.Select(x => x.PilotName).Distinct().Count() == 11;
            Click(miniHeaders[0]);
            sorted &= window.compactLines.Take(4).Select(x => x.PilotName).SequenceEqual(["North Star","Nova","Vega","Rhea"])
                && window.compactLines[0].RankText == "2";
            Click(miniHeaders[0]);
            sorted &= window.compactLines[3].PilotName == "Orion";
            File.WriteAllText(args[1] + "-sort-check.txt", sorted ? "PASS sorting" : "FAIL sorting");
            ok &= sorted;
            var updated = rows.ToArray();
            updated[4] = updated[4] with { Total = 13000000 };
            updated[2] = updated[2] with { Name = "Make nightfall" };
            window.Render(window.last! with { Rows = updated });
            ok &= window.compactLines[0].PilotName == "Vega" && window.compactLines[0].RankText == "5";
            window.Width = 255; // Exercise label shrinking at the previous default width.
            window.BackgroundLevel.Value = 0.45;
            window.Save(args[1] + "-transparent.png");
            ok &= window.backdrop.Opacity == 0.45 && window.Opacity == 1 && window.MiniTotal.Opacity == 1;
            var pilotLabel = window.compactLines.Single(x => x.PilotName == "Make nightfall").Children.OfType<PilotLabel>().Single();
            ok &= pilotLabel.FontSize < 12 && pilotLabel.FontSize >= 9.5;
            window.BackgroundLevel.Value = 1;
            window.Width = 420;
            window.Save(args[1] + "-pin-wide.png");
            ok &= pilotLabel.FontSize == 12;
            window.Width = 306;
            window.Height = 70;
            window.Save(args[1] + "-pin-short.png");
            ok &= window.PinnedRows.Children.Count == 0 && window.MiniScroll.ScrollableHeight > 0;
            var many = Enumerable.Range(1, 256).Select(i => new Row($"Pilot {i}", i * 1000L, 257 - i, true)).ToArray();
            var extra = many.TakeLast(12).Select(x => x.Name).ToArray();
            window.mine.UnionWith(extra);
            window.Render(window.last! with { Rows = many });
            ok &= window.compactLines.Count == 22 && window.compactLines[0].RankText == "256" &&
                window.compactLines[11].RankText == "245" && window.compactLines[12].RankText == "1";
            window.mine.ExceptWith(extra);
            window.Height = 320;
            window.PinMine.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            window.mine.Remove("North Star");
            window.Render(window.last! with { Rows = rows });
            ok &= window.compactLines.Count == 10 && window.compactLines[0].PilotName == "Orion";
            var motion = new RankMotion();
            var sample = new Line();
            motion.Begin(34);
            motion.Place(sample, "Nova", 3, 34, true);
            motion.Begin(34);
            motion.Place(sample, "Nova", 1, 34, true);
            ok &= ((TranslateTransform)sample.RenderTransform).HasAnimatedProperties == SystemParameters.ClientAreaAnimation;
            int[] hits = [13, 12, 14, 10, 0, 11, 16, 15, 17];
            int index = 0;
            foreach (int y in new[] { 2, 100, 318 })
                foreach (int x in new[] { 2, 100, 304 })
                    ok &= ResizeHit(new Point(x, y), 306, 320) == hits[index++];
            window.Width = 420;
            window.Save(args[1] + "-wide.png");
            ok &= window.Height == 320 && window.MiniRows.ActualWidth > 400;
            window.Height = 70;
            window.Save(args[1] + "-short.png");
            ok &= window.Width == 420 && window.MiniScroll.ScrollableHeight > 0;
            Click(miniHeaders[2]);
            ok &= window.compactLines[0].PilotName == "North Star";
            window.Render(window.last! with { Rows = rows[..2] });
            ok &= window.compactLines.Count(x => x.Visibility == Visibility.Visible) == 2;
            window.BackToBoard.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            ok &= window.Width == 510 && window.Height == 640 && window.onlyMine && window.Rows.Children.Count == 1;
            window.SetCompact(true);
            ok &= window.Width == 420 && window.Height == 70;
            window.Width = 210;
            window.Height = 400;
            window.Save(args[1] + "-narrow.png");
            ok &= window.MiniRows.ActualWidth <= 210 && window.MiniScroll.ScrollableHeight == 0;
            window.BackToBoard.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            try { TestLayoutRestore(args[1]); }
            catch (Exception ex)
            {
                File.WriteAllText(args[1] + "-layout-check.txt", ex.ToString());
                ok = false;
            }
            File.WriteAllText(args[1] + "-compact-check.txt", ok ? "PASS compact" : "FAIL compact");
            if (!ok) Environment.ExitCode = 1;
            window.tray.Dispose(); app.Shutdown(); return;
        }
        app.Run(window);
    }
    static void TestLayoutRestore(string output)
    {
        var dir = Directory.CreateTempSubdirectory("OrbitLayout-");
        MainWindow Open()
        {
            var w = new MainWindow { local = dir.FullName, WindowStartupLocation = WindowStartupLocation.Manual };
            new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
            w.ShowBoard();
            return w;
        }
        try
        {
            File.WriteAllLines(Path.Combine(dir.FullName, SettingsFile), ["dps.example.com", 0.7.ToString(), "119", "False"]);
            var first = Open();
            if (first.compact || first.pinMine || first.AutoSave.IsChecked != false || first.BackgroundLevel.Value != 0.7)
                throw new Exception("Legacy preference migration failed");
            first.SetCompact(true);
            first.Width = 358; first.Height = 214;
            var area = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            var target = new System.Drawing.Point(area.Left + 61, area.Top + 72);
            first.RestorePosition(target);
            first.PinMineClick(first, new());
            first.Close();
            var second = Open();
            if (!second.compact || !second.pinMine || second.WindowPosition() != target ||
                Math.Abs(second.Width - 358) > 1 || Math.Abs(second.Height - 214) > 1 || second.AutoSave.IsChecked != false)
                throw new Exception($"Restore failed: {second.compact} {second.pinMine} {second.WindowPosition()} {second.Width}x{second.Height}");
            second.PinMineClick(second, new());
            second.SetCompact(false);
            second.Close();
            var third = Open();
            if (third.compact || third.pinMine) throw new Exception("Returning to full board or unpinning did not persist");
            third.SetCompact(true);
            if (third.WindowPosition() != target || Math.Abs(third.Width - 358) > 1 || Math.Abs(third.Height - 214) > 1)
                throw new Exception("Full board overwrote compact bounds");
            third.RestorePosition(new System.Drawing.Point(999999, 999999));
            if (third.WindowPosition() is not { } actual || !System.Windows.Forms.Screen.FromPoint(actual).WorkingArea.Contains(actual))
                throw new Exception("Window outside screen");
            third.Close();
            File.WriteAllText(third.CompactFile, "{");
            var fourth = Open();
            if (fourth.compact || fourth.pinMine || fourth.compactSize != null) throw new Exception("Invalid layout fallback failed");
            fourth.Close();
            File.WriteAllText(output + "-layout-check.txt", "PASS " + Path.GetFileName(third.CompactFile) + " / restart / bounds / pin and unpin / full mode / legacy / offscreen / corrupt file");
        }
        finally
        {
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }
    void Save(string path)
    {
        SaveVisual((FrameworkElement)Content, Width, Height, path);
    }
    static void SaveVisual(FrameworkElement visual, double width, double height, string path)
    {
        visual.Measure(new Size(width, height)); visual.Arrange(new Rect(0, 0, width, height)); visual.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path); enc.Save(f);
    }
}
