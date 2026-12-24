using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace App;

public partial class MainWindow
{
    // Only brushes fade. Window opacity would also dim every number and label.
    readonly SolidColorBrush backdrop = Brush("#101722").Clone();
    readonly SolidColorBrush surface = Brush("#192638").Clone();
    readonly SolidColorBrush stripe = Brush("#162032").Clone();
    readonly SolidColorBrush localRow = Brush("#214773").Clone();

    void SetupBackground()
    {
        FullView.Background = Mini.Background = backdrop;
        StatsSurface.Background = ColumnSurface.Background = MiniSurface.Background = surface;
        BackgroundLevel.ValueChanged += (_, e) =>
        {
            backdrop.Opacity = e.NewValue;
            surface.Opacity = stripe.Opacity = e.NewValue;
            localRow.Opacity = Math.Max(0.65, e.NewValue);
        };
    }

    Brush RowFill(bool localPilot, int position) =>
        localPilot ? localRow : position % 2 == 0 ? stripe : Brushes.Transparent;

    // Measure only when the pilot, weight or available column width changes.
    sealed class PilotLabel : TextBlock
    {
        readonly double normal;
        public PilotLabel(double size)
        {
            normal = FontSize = size;
            SizeChanged += (_, e) => { if (e.WidthChanged) Fit(); };
        }
        public void ShowName(string name, bool localPilot)
        {
            var weight = localPilot ? FontWeights.SemiBold : FontWeights.Normal;
            if (Text == name && FontWeight == weight) return;
            Text = name;
            FontWeight = weight;
            Fit();
        }
        void Fit()
        {
            if (ActualWidth <= 0 || Text.Length == 0) return;
            var measured = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), normal, Foreground,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            FontSize = Math.Clamp(normal * (ActualWidth - 1) / Math.Max(1, measured.Width), 9.5, normal);
        }
    }

    // Rows are reused by position. Track pilots by name so mid-animation updates
    // start from their current visual position instead of the old destination.
    sealed class RankMotion
    {
        readonly Dictionary<string, (int index, TranslateTransform shift)> positions = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, double> previous = new(StringComparer.OrdinalIgnoreCase);
        public void Clear() { positions.Clear(); previous.Clear(); }
        public void Begin(double step)
        {
            previous.Clear();
            foreach (var pair in positions)
                previous[pair.Key] = pair.Value.index * step + pair.Value.shift.Y;
            positions.Clear();
        }
        public void Place(FrameworkElement row, string name, int index, double step, bool inView)
        {
            if (row.RenderTransform is not TranslateTransform shift)
                row.RenderTransform = shift = new TranslateTransform();
            positions[name] = (index, shift);
            double offset = previous.TryGetValue(name, out double y) ? y - index * step : 0;
            if (!inView || !SystemParameters.ClientAreaAnimation || Math.Abs(offset) < 0.5)
            {
                if (shift.HasAnimatedProperties) shift.BeginAnimation(TranslateTransform.YProperty, null);
                return;
            }
            var slide = new DoubleAnimation(Math.Clamp(offset, -step * 6, step * 6), 0,
                TimeSpan.FromMilliseconds(230)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            shift.BeginAnimation(TranslateTransform.YProperty, slide);
        }
    }
    readonly RankMotion fullMotion = new(), miniMotion = new();
}
