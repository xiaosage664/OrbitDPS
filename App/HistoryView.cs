using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Fleet;

namespace App;

public partial class MainWindow
{
    void HistoryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var battles = BattleHistory.Read(HistoryFolder).Take(100).ToArray();
            if (battles.Length == 0)
            {
                MessageBox.Show(this, "本机暂无战绩。开启自动保存后，结束、重置或离开房间时会记录已收到的统计。", "OrbitDPS · 战绩");
                return;
            }
            var view = HistoryView(battles);
            view.Owner = this;
            view.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "无法读取战绩目录，请检查目录权限。", "Orbit");
        }
    }

    Window HistoryView(Battle[] battles)
    {
        var root = new DockPanel { Margin = new Thickness(18), Background = Brush("#101722") };
        var window = new Window
        {
            Content = root, Background = Brush("#101722"), Foreground = Light, FontSize = 14,
            Title = "OrbitDPS · 本机战绩", Width = 630, Height = Math.Min(740, SystemParameters.WorkArea.Height), MinHeight = 480, MinWidth = 516,
            Topmost = this.Topmost, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        void Top(FrameworkElement element)
        {
            element.Margin = new Thickness(0, 0, 0, 12);
            DockPanel.SetDock(element, Dock.Top);
            root.Children.Add(element);
        }
        Top(new TextBlock { Text = "战斗记录   /   本机最近 100 场", Foreground = Ice, FontWeight = FontWeights.Bold });
        var select = new ComboBox { ItemsSource = battles, DisplayMemberPath = "Label", Padding = new Thickness(8) };
        Top(select);
        var stats = new TextBlock { FontSize = 15 };
        Top(stats);
        var note = new TextBlock { Foreground = Dim, FontSize = 12 };
        Top(note);
        var list = new StackPanel();

        var mode = new ComboBox { ItemsSource = new[] { "伤害  DPS", "维修  RPS" }, SelectedIndex = repairs ? 1 : 0, Padding = new Thickness(8) };
        Top(mode);
        var plot = new TrendPlot { Height = 180 };
        Top(plot);
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        select.SelectionChanged += (_, _) => ShowScores();
        mode.SelectionChanged += (_, _) => ShowScores();
        void ShowScores()
        {
            if (select.SelectedItem is not Battle b) return;
            bool heal = mode.SelectedIndex == 1;
            string metric = heal ? "维修" : "伤害";
            if (heal) b = b with { Scores = b.Scores.Select(x => x with { Damage = x.Repairs }).OrderByDescending(x => x.Damage).ToArray() };
            plot.Set(b.Trend ?? Array.Empty<TrendPoint>(), heal);
            plot.Visibility = b.Trend is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            var released = heal ? b.RetiredRepairs : b.RetiredDamage;
            var sum = b.Scores.Sum(x => x.Damage) + released;
            var localDamage = b.Scores.Where(x => x.Mine).Sum(x => x.Damage);
            stats.Text = $"{b.Seconds / 60:D2}:{b.Seconds % 60:D2}    舰队{metric} {sum:N0}    本机 {localDamage:N0}";
            note.Text = b.Finished ? $"按累计{metric}排名 · 高亮为本机角色" : "未收到最终结算 · 以下为本机最后可见数据";
            if (released > 0) note.Text += $" · 含已释放角色 {released:N0}";
            list.Children.Clear();
            for (int i = -1; i < b.Scores.Length; i++)
            {
                var score = i < 0 ? null : b.Scores[i];
                var line = new DockPanel { Height = 34, Background = score?.Mine == true ? Accent : i % 2 == 0 ? Band : Brushes.Transparent };
                void Cell(string text, double width, bool right)
                {
                    var cell = new TextBlock { Text = text, Width = width, VerticalAlignment = VerticalAlignment.Center,
                        TextAlignment = right ? TextAlignment.Right : TextAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = score == null ? Dim : score.Mine ? Ice : Light, Padding = new Thickness(6, 0, 6, 0) };
                    DockPanel.SetDock(cell, right ? Dock.Right : Dock.Left);
                    line.Children.Add(cell);
                }
                Cell(score == null ? "#" : (i + 1).ToString(), 44, false);
                Cell(score == null ? "占比" : (sum == 0 ? 0 : score.Damage / (double)sum).ToString("P1"), 86, true);
                Cell(score == null ? "累计" + metric : score.Damage.ToString("N0"), 115, true);
                Cell(score == null ? (heal ? "平均 RPS" : "平均 DPS") : b.Seconds > 0 ? (score.Damage / (double)b.Seconds).ToString("N0") : "—", 100, true);
                Cell(score?.Name ?? "角色", double.NaN, false);
                list.Children.Add(line);
            }
        }
        select.SelectedIndex = 0;
        return window;
    }
}
