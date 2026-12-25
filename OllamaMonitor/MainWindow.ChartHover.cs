
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OllamaMonitor;

public partial class MainWindow
{
    private bool _chartHoverInitialized;

    private readonly Dictionary<Canvas, List<UIElement>>
        _hoverElements = new();

    private void InitializeChartHover()
    {
        if (_chartHoverInitialized)
            return;

        _chartHoverInitialized = true;

        foreach (var canvas in new[]
        {
            GenerationChart,
            LoadChart,
            MemoryChart,
            TemperatureChart,
            PowerChart
        })
        {
            canvas.Background ??= Brushes.Transparent;

            canvas.MouseMove += ChartHoverMove;

            canvas.MouseLeave += (_, _) =>
                ClearChartHover(canvas);
        }
    }

    private void ClearChartHover(Canvas canvas)
    {
        if (!_hoverElements.TryGetValue(
            canvas, out var elements))
            return;

        foreach (var element in elements)
            canvas.Children.Remove(element);

        elements.Clear();
    }

    private void AddHoverElement(
        Canvas canvas,
        UIElement element)
    {
        if (!_hoverElements.TryGetValue(
            canvas, out var elements))
        {
            elements = new List<UIElement>();
            _hoverElements[canvas] = elements;
        }

        element.IsHitTestVisible = false;

        Panel.SetZIndex(element, 1000);

        elements.Add(element);
        canvas.Children.Add(element);
    }

    private void ChartHoverMove(
        object sender,
        MouseEventArgs e)
    {
        if (sender is Canvas canvas)
        {
            UpdateChartHover(
                canvas, e.GetPosition(canvas));
        }
    }

    private void UpdateChartHover(
        Canvas canvas,
        Point mouse)
    {
        ClearChartHover(canvas);

        if (!_chartData.TryGetValue(
            canvas, out var data))
            return;

        bool isGeneration =
            ReferenceEquals(canvas, GenerationChart);

        const double left = 64;
        const double right = 18;
        const double top = 28;
        const double bottom = 28;

        double width = canvas.ActualWidth;
        double height = canvas.ActualHeight;

        double plotWidth =
            width - left - right;

        double plotHeight =
            height - top - bottom;

        if (plotWidth <= 0 ||
            plotHeight <= 0)
            return;

        if (mouse.X < left ||
            mouse.X > left + plotWidth ||
            mouse.Y < top ||
            mouse.Y > top + plotHeight)
            return;

        var allPoints = data.Series
            .SelectMany(s => s.Points)
            .ToList();

        var validPoints = allPoints
            .Where(p => p.Value.HasValue)
            .OrderBy(p => p.Time)
            .ToList();

        if (validPoints.Count == 0)
            return;

        var firstTime =
            allPoints.Min(p => p.Time);

        var lastTime =
            allPoints.Max(p => p.Time);

        double totalSeconds =
            (lastTime - firstTime).TotalSeconds;

        double fraction = Math.Clamp(
            (mouse.X - left) / plotWidth,
            0, 1);

        var targetTime = firstTime.AddSeconds(
            totalSeconds * fraction);

        var nearest = validPoints.MinBy(
            p => Math.Abs(
                (p.Time - targetTime)
                .TotalSeconds));

        if (nearest == null)
            return;

        double tolerance = data.MaxGap.HasValue
            ? data.MaxGap.Value.TotalSeconds / 2
            : Math.Max(
                0.001,
                totalSeconds * 12 / plotWidth);

        if (!isGeneration &&
            totalSeconds > 0 &&
            Math.Abs(
                (nearest.Time - targetTime)
                .TotalSeconds) > tolerance)
        {
            return;
        }

        var selectedTime = isGeneration &&
                           totalSeconds > 0
            ? targetTime
            : nearest.Time;

        double maxValue = data.Maximum ??
            NiceMaximum(
                validPoints.Max(
                    p => p.Value!.Value));

        maxValue = Math.Max(1, maxValue);

        double x = totalSeconds <= 0
            ? left + plotWidth / 2
            : left +
                (selectedTime - firstTime)
                .TotalSeconds /
                totalSeconds * plotWidth;

        var crosshair = new Line
        {
            X1 = x,
            X2 = x,
            Y1 = top,
            Y2 = top + plotHeight,

            Stroke = Brushes.LightGray,
            StrokeThickness = 1,

            StrokeDashArray =
                new DoubleCollection { 4, 3 },

            Opacity = 0.8
        };

        AddHoverElement(canvas, crosshair);

        var content = new StackPanel();

        content.Children.Add(new TextBlock
        {
            Text = selectedTime.ToLocalTime()
                .ToString("dd.MM.yyyy HH:mm:ss"),

            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,

            FontSize = 12,

            Margin = new Thickness(
                0, 0, 0, 8)
        });

        foreach (var series in data.Series)
        {
            double? value = null;
            bool estimated = false;

            var point = series.Points
                .FirstOrDefault(
                    p => p.Time == selectedTime &&
                         p.Value.HasValue);

            if (point != null)
            {
                value = point.Value;
            }
            else if (isGeneration)
            {
                var points = series.Points
                    .Where(p => p.Value.HasValue)
                    .OrderBy(p => p.Time)
                    .ToList();

                var before = points.LastOrDefault(
                    p => p.Time <= selectedTime);

                var after = points.FirstOrDefault(
                    p => p.Time >= selectedTime);

                if (before != null &&
                    after != null)
                {
                    double interval =
                        (after.Time - before.Time)
                        .TotalSeconds;

                    if (interval <= 0)
                    {
                        value = before.Value;
                    }
                    else
                    {
                        double position =
                            (selectedTime - before.Time)
                            .TotalSeconds / interval;

                        value = before.Value!.Value +
                            (after.Value!.Value -
                             before.Value.Value)
                            * position;

                        estimated = true;
                    }
                }
            }

            if (!value.HasValue)
            {
                content.Children.Add(
                    new TextBlock
                    {
                        Text = $"{series.Name}: N/A",
                        Foreground = series.Color,
                        FontSize = 12
                    });

                continue;
            }

            double y = top + plotHeight -
                Math.Clamp(
                    value.Value / maxValue, 0, 1)
                * plotHeight;

            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,

                Fill = series.Color,
                Stroke = Brushes.White,
                StrokeThickness = 1.5
            };

            Canvas.SetLeft(dot, x - 4.5);
            Canvas.SetTop(dot, y - 4.5);

            AddHoverElement(canvas, dot);

            string suffix = estimated
                ? " (Estimated)"
                : "";

            content.Children.Add(
                new TextBlock
                {
                    Text =
                        $"{series.Name}: " +
                        $"{value.Value:N2} " +
                        $"{data.Unit}{suffix}",

                    Foreground = series.Color,
                    FontSize = 12,

                    Margin = new Thickness(
                        0, 2, 0, 2)
                });
        }

        var tooltip = new Border
        {
            Background = new SolidColorBrush(
                Color.FromRgb(36, 43, 53)),

            BorderBrush = new SolidColorBrush(
                Color.FromRgb(100, 116, 139)),

            BorderThickness = new Thickness(1),

            CornerRadius = new CornerRadius(8),

            Padding = new Thickness(12),

            MinWidth = 175,

            Child = content
        };

        tooltip.Measure(new Size(
            double.PositiveInfinity,
            double.PositiveInfinity));

        double tooltipWidth =
            tooltip.DesiredSize.Width;

        double tooltipHeight =
            tooltip.DesiredSize.Height;

        double tooltipX = x + 15;

        if (tooltipX + tooltipWidth >
            width - 8)
        {
            tooltipX =
                x - tooltipWidth - 15;
        }

        tooltipX = Math.Clamp(
            tooltipX,
            4,
            Math.Max(
                4, width - tooltipWidth - 4));

        double tooltipY = Math.Clamp(
            mouse.Y + 12,
            4,
            Math.Max(
                4, height - tooltipHeight - 4));

        Canvas.SetLeft(tooltip, tooltipX);
        Canvas.SetTop(tooltip, tooltipY);

        AddHoverElement(canvas, tooltip);
    }

    private void RestoreChartHover(Canvas canvas)
    {
        ClearChartHover(canvas);

        if (canvas.IsMouseOver)
        {
            UpdateChartHover(
                canvas,
                Mouse.GetPosition(canvas));
        }
    }
}
