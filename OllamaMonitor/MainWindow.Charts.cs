
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OllamaMonitor;

public partial class MainWindow
{
    private sealed record ChartPoint(
        DateTimeOffset Time,
        double? Value);

    private sealed record ChartSeries(
        string Name,
        Brush Color,
        List<ChartPoint> Points);

    private sealed record ChartData(
        List<ChartSeries> Series,
        string Unit,
        double? Maximum,
        TimeSpan? MaxGap);

    private readonly Dictionary<Canvas, ChartData>
        _chartData = new();

    private bool _chartsInitialized;

    private static readonly Brush ChartGreen =
        new SolidColorBrush(Color.FromRgb(74, 222, 128));

    private static readonly Brush ChartBlue =
        new SolidColorBrush(Color.FromRgb(96, 165, 250));

    private static readonly Brush ChartPurple =
        new SolidColorBrush(Color.FromRgb(167, 139, 250));

    private static readonly Brush ChartOrange =
        new SolidColorBrush(Color.FromRgb(251, 146, 60));

    private static readonly Brush ChartRed =
        new SolidColorBrush(Color.FromRgb(248, 113, 113));

    private static readonly Brush ChartGrid =
        new SolidColorBrush(Color.FromRgb(48, 54, 64));

    private static readonly Brush ChartText =
        new SolidColorBrush(Color.FromRgb(148, 163, 184));

    private void InitializeCharts()
    {
        if (_chartsInitialized)
            return;

        _chartsInitialized = true; InitializeChartHover();

        foreach (var canvas in new[]
        {
            GenerationChart,
            LoadChart,
            MemoryChart,
            TemperatureChart,
            PowerChart
        })
        {
            canvas.SizeChanged += (_, _) =>
            {
                if (_chartData.TryGetValue(
                    canvas, out var data))
                {
                    DrawChart(canvas, data); RestoreChartHover(canvas);
                }
            };
        }
    }

    private async Task RefreshChartsAsync(int hours)
    {
        if (_closing)
            return;

        using var charts = await GetAnalyticsJsonAsync($"/monitor/charts?hours={hours}");
        if (_closing || !CanRefreshVisibleWindow() || MainTabs.SelectedIndex != 2) return;
        var root = charts.RootElement;
        var series = root.GetProperty("series");
        List<ChartPoint> Points(string name) => ReadChartPoints(series.GetProperty(name), "timestamp", "value");
        var generation = Points("generation_speed");
        var cpu = Points("cpu_load");
        var gpu = Points("gpu_load");
        var ram = Points("ram_used_gb");
        var vram = Points("vram_used_gb");
        var temperature = Points("gpu_temperature");
        var power = Points("gpu_power_watts");
        var hardwareGap = TimeSpan.FromSeconds(root.GetProperty("bucket_seconds").GetInt32() * 2 + 15);

        SetChart(
            GenerationChart,
            "tok/s",
            null,
            null,
            new ChartSeries(
                "Generation", ChartGreen, generation));

        SetChart(
            LoadChart,
            "%",
            100,
            hardwareGap,
            new ChartSeries(
                "GPU", ChartGreen, gpu),
            new ChartSeries(
                "CPU", ChartBlue, cpu));

        SetChart(
            MemoryChart,
            "GB",
            null,
            hardwareGap,
            new ChartSeries(
                "VRAM", ChartGreen, vram),
            new ChartSeries(
                "RAM", ChartPurple, ram));

        SetChart(
            TemperatureChart,
            "°C",
            null,
            hardwareGap,
            new ChartSeries(
                "GPU temperature",
                ChartOrange,
                temperature));

        SetChart(
            PowerChart,
            "W",
            null,
            hardwareGap,
            new ChartSeries(
                "GPU power", ChartRed, power));

        AnalyticsStatus.Text += $" | Charts: min/max samples, {root.GetProperty("bucket_seconds").GetInt32()}s buckets";
    }

    private static List<ChartPoint> ReadChartPoints(
        JsonElement array,
        string timeProperty,
        string valueProperty,
        bool completedOnly = false)
    {
        var result = new List<ChartPoint>();

        foreach (var row in array.EnumerateArray())
        {
            if (completedOnly &&
                ReadString(row, "status") != "Completed")
            {
                continue;
            }

            var timestamp = ReadString(
                row, timeProperty);

            if (!DateTimeOffset.TryParse(
                timestamp, out var time))
            {
                continue;
            }

            var value = ReadDouble(
                row, valueProperty);

            if (value.HasValue &&
                (value.Value < 0 ||
                (completedOnly && value.Value == 0)))
            {
                value = null;
            }

            result.Add(new ChartPoint(time, value));
        }

        return result
            .OrderBy(p => p.Time)
            .ToList();
    }

    private void SetChart(
        Canvas canvas,
        string unit,
        double? maximum,
        TimeSpan? maxGap,
        params ChartSeries[] series)
    {
        var data = new ChartData(
            series.ToList(),
            unit,
            maximum,
            maxGap);

        _chartData[canvas] = data;

        DrawChart(canvas, data); RestoreChartHover(canvas);
    }

    private void DrawChart(
        Canvas canvas,
        ChartData data)
    {
        canvas.Children.Clear();

        double width = canvas.ActualWidth;
        double height = canvas.ActualHeight;

        if (width < 150 || height < 80)
            return;

        var allPoints = data.Series
            .SelectMany(s => s.Points)
            .ToList();

        var validPoints = allPoints
            .Where(p => p.Value.HasValue)
            .ToList();

        if (validPoints.Count == 0)
        {
            AddChartLabel(
                canvas,
                "No data for selected period",
                16, 16);

            return;
        }

        const double left = 64;
        const double right = 18;
        const double top = 28;
        const double bottom = 28;

        double plotWidth =
            width - left - right;

        double plotHeight =
            height - top - bottom;

        if (plotWidth <= 0 || plotHeight <= 0)
            return;

        var firstTime = allPoints.Min(p => p.Time);
        var lastTime = allPoints.Max(p => p.Time);

        double totalSeconds =
            (lastTime - firstTime).TotalSeconds;

        double maxValue = data.Maximum ??
            NiceMaximum(
                validPoints.Max(p => p.Value!.Value));

        maxValue = Math.Max(1, maxValue);

        double X(DateTimeOffset time)
        {
            if (totalSeconds <= 0)
                return left + plotWidth / 2;

            return left +
                (time - firstTime).TotalSeconds /
                totalSeconds * plotWidth;
        }

        double Y(double value)
        {
            return top + plotHeight -
                Math.Clamp(value / maxValue, 0, 1)
                * plotHeight;
        }

        // Horizontal grid and value labels.

        for (int i = 0; i <= 4; i++)
        {
            double value = maxValue * i / 4;
            double y = Y(value);

            AddChartLine(
                canvas,
                left, y,
                left + plotWidth, y,
                ChartGrid, 1);

            AddChartLabel(
                canvas,
                $"{value:0.#} {data.Unit}",
                4,
                y - 8);
        }

        // Time axis.

        int ticks = width > 700 ? 5 : 3;

        if (totalSeconds <= 0)
            ticks = 1;

        for (int i = 0; i < ticks; i++)
        {
            double fraction = ticks == 1
                ? 0.5
                : (double)i / (ticks - 1);

            double x = left + fraction * plotWidth;

            var time = firstTime.AddSeconds(
                totalSeconds * fraction);

            AddChartLine(
                canvas,
                x, top,
                x, top + plotHeight,
                ChartGrid, 1);

            string format = totalSeconds >= 86400
                ? "dd.MM HH:mm"
                : totalSeconds < 120
                    ? "HH:mm:ss"
                    : "HH:mm";

            var label = AddChartLabel(
                canvas,
                time.ToLocalTime().ToString(format),
                0,
                height - bottom + 7);

            label.Measure(new Size(
                double.PositiveInfinity,
                double.PositiveInfinity));

            Canvas.SetLeft(
                label,
                Math.Clamp(
                    x - label.DesiredSize.Width / 2,
                    0,
                    Math.Max(
                        0,
                        width - label.DesiredSize.Width)));
        }

        // Series legend.

        double legendX = left;

        foreach (var series in data.Series)
        {
            var label = AddChartLabel(
                canvas,
                series.Name,
                legendX,
                4,
                series.Color);

            label.Measure(new Size(
                double.PositiveInfinity,
                double.PositiveInfinity));

            legendX += label.DesiredSize.Width + 22;
        }

        // Data series.

        foreach (var series in data.Series)
        {
            var segment = new List<Point>();
            ChartPoint? previous = null;

            void FlushSegment()
            {
                if (segment.Count == 0)
                    return;

                if (segment.Count == 1)
                {
                    var dot = new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = series.Color
                    };

                    Canvas.SetLeft(
                        dot, segment[0].X - 3);

                    Canvas.SetTop(
                        dot, segment[0].Y - 3);

                    canvas.Children.Add(dot);
                }
                else
                {
                    var line = new Polyline
                    {
                        Stroke = series.Color,
                        StrokeThickness = 1.8,
                        StrokeLineJoin =
                            PenLineJoin.Round,
                        Points =
                            new PointCollection(segment)
                    };

                    canvas.Children.Add(line);
                }

                segment.Clear();
            }

            foreach (var point in series.Points)
            {
                if (!point.Value.HasValue)
                {
                    FlushSegment();
                    previous = null;
                    continue;
                }

                if (previous != null &&
                    data.MaxGap.HasValue &&
                    point.Time - previous.Time >
                    data.MaxGap.Value)
                {
                    FlushSegment();
                }

                segment.Add(new Point(
                    X(point.Time),
                    Y(point.Value.Value)));

                previous = point;
            }

            FlushSegment();

            // Individual markers for small datasets.

            if (series.Points.Count <= 60)
            {
                foreach (var point in series.Points)
                {
                    if (!point.Value.HasValue)
                        continue;

                    var dot = new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = series.Color,

                        ToolTip =
                            $"{series.Name}\n" +
                            $"{point.Time.ToLocalTime():dd.MM.yyyy HH:mm:ss}\n" +
                            $"{point.Value.Value:F2} {data.Unit}"
                    };

                    Canvas.SetLeft(
                        dot, X(point.Time) - 3);

                    Canvas.SetTop(
                        dot, Y(point.Value.Value) - 3);

                    canvas.Children.Add(dot);
                }
            }
        }
    }

    private static double NiceMaximum(double value)
    {
        if (!double.IsFinite(value) || value <= 0)
            return 1;

        double magnitude = Math.Pow(
            10, Math.Floor(Math.Log10(value)));

        double normalized = value / magnitude;

        double rounded =
            normalized <= 1 ? 1 :
            normalized <= 2 ? 2 :
            normalized <= 5 ? 5 : 10;

        return rounded * magnitude;
    }

    private static void AddChartLine(
        Canvas canvas,
        double x1,
        double y1,
        double x2,
        double y2,
        Brush brush,
        double thickness)
    {
        canvas.Children.Add(new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = brush,
            StrokeThickness = thickness,
            IsHitTestVisible = false
        });
    }

    private static TextBlock AddChartLabel(
        Canvas canvas,
        string text,
        double x,
        double y,
        Brush? color = null)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = color ?? ChartText,
            IsHitTestVisible = false
        };

        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);

        canvas.Children.Add(label);

        return label;
    }
}


