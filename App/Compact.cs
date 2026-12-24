using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Fleet;

namespace App;

public partial class MainWindow
{
    bool compact;
    Size previousSize, previousMin;
    Size? compactSize;
    ResizeMode previousResize;
    readonly List<CompactRow> compactLines = new();
    bool pinMine;
    int pinnedCount;
    double rowHeight = 18;

    void PinMineClick(object sender, RoutedEventArgs e)
    {
        SetPinned(!pinMine);
        SaveCompactPreferences(true);
        MiniScroll.ScrollToTop();
        if (last != null) Render(last);
    }

    void SetPinned(bool value)
    {
        pinMine = value;
        PinMine.Background = pinMine ? Ice : Brush("#2B405D");
        PinMine.Foreground = pinMine ? Brush("#0B2039") : Light;
        PinMine.ToolTip = pinMine ? $"已按{AmountLabel}置顶本机角色，点击取消" : $"将所有本机角色按{AmountLabel}置顶，保留舰队名次";
    }

    void MiniBodyChanged(object sender, SizeChangedEventArgs e)
    {
        MiniLogo.Visibility = e.NewSize.Width < 260 ? Visibility.Collapsed : Visibility.Visible;
        LayoutCompactRows();
    }

    void LayoutCompactRows()
    {
        int count = compactLines.Count;
        double height = MiniBody.ActualHeight;
        rowHeight = Math.Clamp(height / Math.Max(1, count), 18, count >= 10 ? double.PositiveInfinity : 32);
        // If the pinned group would use the entire viewport, allow scrolling through everyone.
        int fixedCount = (pinnedCount + (count > pinnedCount ? 1 : 0)) * rowHeight <= height + 0.01 ? pinnedCount : 0;
        if (PinnedRows.Children.Count != fixedCount || MiniRows.Children.Count != count - fixedCount)
        {
            PinnedRows.Children.Clear();
            MiniRows.Children.Clear();
            for (int i = 0; i < count; i++)
                (i < fixedCount ? PinnedRows : MiniRows).Children.Add(compactLines[i]);
        }
        PinnedRows.Rows = Math.Max(1, fixedCount);
        MiniRows.Rows = Math.Max(1, count - fixedCount);
        PinnedRows.Height = fixedCount * rowHeight;
        MiniRows.Height = (count - fixedCount) * rowHeight;
    }

    readonly CompactRow compactHeader = new(true);

    void CompactClick(object sender, RoutedEventArgs e) => SetCompact(true);
    void BackToBoardClick(object sender, RoutedEventArgs e) => SetCompact(false);

    // WM_NCHITTEST uses screen pixels. Keep the grip width in WPF logical units.
    static int ResizeHit(Point p, double width, double height)
    {
        const int left = 10, right = 11, top = 12, topLeft = 13, topRight = 14,
            bottom = 15, bottomLeft = 16, bottomRight = 17;
        const double edge = 6;
        if (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height) return 0;
        bool west = p.X < edge, east = p.X >= width - edge;
        if (p.Y < edge) return west ? topLeft : east ? topRight : top;
        if (p.Y >= height - edge) return west ? bottomLeft : east ? bottomRight : bottom;
        return west ? left : east ? right : 0;
    }

    Point? dragStart;
    void MiniDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = null;
        if (MiniHead.IsMouseOver || PinMine.IsMouseOver || MiniMetric.IsMouseOver || BackToBoard.IsMouseOver) return;
        dragStart = e.GetPosition(this);
        if (e.ClickCount >= 2) SetCompact(false);
        e.Handled = true;
    }

    void MiniMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { dragStart = null; return; }
        if (dragStart is not Point start || PinMine.IsMouseCaptured || MiniMetric.IsMouseCaptured || BackToBoard.IsMouseCaptured) return;
        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance) DragMove();
    }

    void SetCompact(bool enable)
    {
        if (compact == enable || Panel.Visibility != Visibility.Visible) return;
        compact = enable;
        miniMotion.Clear(); fullMotion.Clear();
        if (enable)
        {
            fullPosition = WindowPosition();
            previousSize = new Size(Width, Height);
            previousMin = new Size(MinWidth, MinHeight);
            previousResize = ResizeMode;
            Settings.Visibility = Visibility.Collapsed;
            FullView.Visibility = Visibility.Collapsed;
            ResizeMode = ResizeMode.CanResize;
            MinWidth = 210;
            MinHeight = 70;
            Width = compactSize?.Width ?? previousSize.Width * 0.6;
            Height = compactSize?.Height ?? previousSize.Height / 2;
            MiniScroll.ScrollToTop();
            MiniHead.Content ??= compactHeader;
            Mini.Visibility = Visibility.Visible;
            RestorePosition(compactPosition);
            SaveCompactPreferences(true);
            if (last == null) RenderCompact(null, Array.Empty<Row>());
        }
        else
        {
            SaveCompactPreferences(false);
            Mini.Visibility = Visibility.Collapsed;
            Width = previousSize.Width;
            Height = previousSize.Height;
            MinWidth = previousMin.Width;
            MinHeight = previousMin.Height;
            ResizeMode = previousResize;
            FullView.Visibility = Visibility.Visible;
            RestorePosition(fullPosition);
        }
        if (last != null) Render(last);
    }

    void RenderCompact(Board? board, Row[] ranked)
    {
        MiniTotal.Text = board == null ? "—" : board.Rows.Sum(row => row.Live).ToString("N0");
        compactHeader.Set(false, sort + 2, "#", "角色",
            SortLabel(0, "实时"), SortLabel(1, "平均"), SortLabel(2, AmountLabel));
        var entries = ranked.Select((pilot, i) => (pilot, rank: i + 1));
        var pinned = pinMine
            ? entries.Where(item => mine.Contains(item.pilot.Name)).OrderByDescending(item => item.pilot.Total)
                .ThenBy(item => item.pilot.Name, StringComparer.Ordinal).ToArray()
            : [];
        var display = pinned.Concat(entries.Take(10).Where(item => !pinMine || !mine.Contains(item.pilot.Name))).ToArray();
        pinnedCount = pinned.Length;
        while (compactLines.Count < display.Length) compactLines.Add(new CompactRow(false));
        if (compactLines.Count > display.Length) compactLines.RemoveRange(display.Length, compactLines.Count - display.Length);
        LayoutCompactRows();
        miniMotion.Begin(rowHeight);
        for (int i = 0; i < display.Length; i++)
        {
            var (x, rank) = display[i];
            var line = compactLines[i];
            bool localPilot = mine.Contains(x.Name);
            line.Background = RowFill(localPilot, i + 1);
            line.Set(localPilot, sort + 2, rank.ToString(), x.Name, x.Live.ToString("N0"),
                board!.Seconds == 0 ? "—" : x.Average(board.Seconds).ToString("N0"), x.Total.ToString("N0"));
            miniMotion.Place(line, x.Name, i, rowHeight, Mini.IsVisible);
        }
    }

    sealed class CompactRow : Grid
    {
        readonly TextBlock[] values = new TextBlock[5];
        public string RankText => values[0].Text;
        public string PilotName => values[1].Text;
        readonly bool header;
        readonly Border marker = LocalMarker();
        public CompactRow(bool heading)
        {
            header = heading;
            Children.Add(marker);
            var weights = new[] { 20, 70, 45, 45, 73 };
            for (int i = 0; i < weights.Length; i++)
            {
                ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(weights[i], GridUnitType.Star),
                    MaxWidth = i switch { 0 => 26, 1 => double.PositiveInfinity, 4 => 99, _ => 68 }
                });
                var text = values[i] = i == 1 && !heading ? new PilotLabel(12) : new TextBlock();
                text.FontSize = heading ? 10.5 : 12;
                text.FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.VerticalAlignment = VerticalAlignment.Center;
                FrameworkElement cell = text;
                if (i != 1)
                    cell = new Viewbox { Child = text, StretchDirection = StretchDirection.DownOnly,
                        HorizontalAlignment = i == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Right };
                cell.Margin = new Thickness(i == 0 || i >= 3 ? 4 : 1, 0, i == 4 ? 6 : 2, 0);
                if (heading && i >= 2)
                    cell = new Button
                    {
                        Content = cell, Tag = (i - 2).ToString(), Background = Brushes.Transparent,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(0), Margin = new Thickness(0),
                        ToolTip = "点击排序，再次点击切换升降序"
                    };
                SetColumn(cell, i);
                Children.Add(cell);
            }
        }
        public void Set(bool localPilot, int active, params string[] data)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] is PilotLabel label) label.ShowName(data[i], localPilot);
                else values[i].Text = data[i];
                StyleScore(values[i], i, active, localPilot, header);
            }
            marker.Visibility = localPilot ? Visibility.Visible : Visibility.Collapsed;
            values[1].ToolTip = header ? null : data[1];
        }
    }
}
