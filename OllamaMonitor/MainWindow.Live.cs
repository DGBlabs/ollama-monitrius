
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace OllamaMonitor;

public partial class MainWindow
{
    private TextBlock? _lastMeasuredGeneration;
    private DateTime _lastMeasuredRefreshUtc;
    private bool _liveInitialized;
    private bool _liveBusy;

    private DispatcherTimer? _liveTimer;
    private TextBlock? _liveStatus;
    private TextBlock? _liveCalibration;
    private TextBlock? _liveNote;
    private ProgressBar? _liveCalibrationBar;

    private readonly Dictionary<string, TextBlock>
        _liveValues = new();

    private static Brush LiveBrush(string color)
    {
        return (Brush)new BrushConverter()
            .ConvertFromString(color)!;
    }

    private void InitializeLive()
    {
        if (_liveInitialized)
            return;

        if (MainTabs.Items[0] is not TabItem tab ||
            tab.Content is not ScrollViewer scroll ||
            scroll.Content is not StackPanel parent)
        {
            return;
        }

        _liveInitialized = true;

        var content = new StackPanel();

        var header = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 14)
        };

        _liveStatus = new TextBlock
        {
            Text = "Connecting...",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = LiveBrush("#94A3B8"),
            VerticalAlignment = VerticalAlignment.Center
        };

        DockPanel.SetDock(_liveStatus, Dock.Right);

        header.Children.Add(_liveStatus);

        header.Children.Add(new TextBlock
        {
            Text = "LIVE PERFORMANCE",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold
        });

        content.Children.Add(header);

        var grid = new UniformGrid
        {
            Columns = 3
        };

        AddLiveMetric(
            grid, "speed",
            "Estimated speed", "#4ADE80");

        AddLiveMetric(
            grid, "average",
            "Average speed", "#4ADE80");

        AddLiveMetric(
            grid, "tokens",
            "Estimated output tokens", "#F1F5F9");

        AddLiveMetric(
            grid, "ttft",
            "Time to first output", "#60A5FA");

        AddLiveMetric(
            grid, "elapsed",
            "Elapsed time", "#F1F5F9");

        AddLiveMetric(
            grid, "requests",
            "Active requests", "#A78BFA");

        content.Children.Add(grid);

        _liveCalibration = new TextBlock
        {
            Text = "Calibration: waiting for data...",
            Foreground = LiveBrush("#94A3B8"),
            Margin = new Thickness(0, 14, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        content.Children.Add(_liveCalibration);

        _liveCalibrationBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 20,
            Value = 0,
            Height = 6,
            Foreground = LiveBrush("#60A5FA")
        };

        content.Children.Add(_liveCalibrationBar);

        _liveNote = new TextBlock
        {
            Text =
                "Live token metrics are estimated. " +
                "Final metrics are provided by Ollama.",

            Foreground = LiveBrush("#94A3B8"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };

        content.Children.Add(_liveNote); _lastMeasuredGeneration = new TextBlock { Text = "Last measured generation: N/A", Foreground = _liveNote.Foreground, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) }; content.Children.Add(_lastMeasuredGeneration);

        var panel = new Border
        {
            Style = (Style)FindResource("Panel"),
            Child = content
        };

        parent.Children.Insert(
            Math.Min(1, parent.Children.Count),
            panel);

        _liveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };

        _liveTimer.Tick += async (_, _) =>
            await RefreshLiveAsync();

        MainTabs.SelectionChanged += async (_, e) =>
        {
            if (ReferenceEquals(e.Source, MainTabs) &&
                MainTabs.SelectedIndex == 0)
            {
                await RefreshLiveAsync();
            }
        };

        Closed += (_, _) =>
        {
            _liveTimer?.Stop();
        };

        _liveTimer.Start();
    }

    private void AddLiveMetric(
        Panel parent,
        string key,
        string title,
        string color)
    {
        var stack = new StackPanel();

        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = LiveBrush("#94A3B8"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });

        var value = new TextBlock
        {
            Text = "--",
            Foreground = LiveBrush(color),
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        stack.Children.Add(value);

        _liveValues[key] = value;

        parent.Children.Add(new Border
        {
            Background = LiveBrush("#151920"),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(4),
            Padding = new Thickness(14),
            Child = stack
        });
    }

    private void SetLiveValue(
        string key, string value)
    {
        if (_liveValues.TryGetValue(
            key, out var text))
        {
            text.Text = value;
        }
    }

    private static double? LiveNumber(
        JsonElement element, string name)
    {
        if (element.ValueKind ==
                JsonValueKind.Object &&
            element.TryGetProperty(
                name, out var value) &&
            value.ValueKind ==
                JsonValueKind.Number &&
            value.TryGetDouble(out var number) &&
            double.IsFinite(number))
        {
            return number;
        }

        return null;
    }

    private static string LiveString(
        JsonElement element, string name)
    {
        if (element.ValueKind ==
                JsonValueKind.Object &&
            element.TryGetProperty(
                name, out var value) &&
            value.ValueKind ==
                JsonValueKind.String)
        {
            return value.GetString() ?? "";
        }

        return "";
    }

    private static string LiveFormat(
        double? value,
        string format,
        string unit = "")
    {
        return value.HasValue
            ? value.Value.ToString(format) + unit
            : "N/A";
    }

    private bool CanRefreshLive()
    {
        return !_closing &&
               IsVisible &&
               WindowState != WindowState.Minimized &&
               MainTabs.SelectedIndex == 0;
    }

    private async Task RefreshLiveAsync()
    {
        if (_connectionChanging || _liveBusy || !CanRefreshLive())
            return;

        _liveBusy = true;

        try
        {
            using var json =
                await GetAnalyticsJsonAsync(
                    "/monitor/live");

            if (!CanRefreshLive())
                return;

            var data = json.RootElement;

            string status =
                LiveString(data, "status");

            int requests = (int)(
                LiveNumber(data, "active_requests")
                ?? 0);

            SetLiveValue(
                "requests", requests.ToString());

            if (_liveStatus != null)
            {
                _liveStatus.Text = status;

                _liveStatus.Foreground =
                    LiveBrush(status switch
                    {
                        "Generating" => "#4ADE80",
                        "Processing" => "#60A5FA",
                        _ => "#94A3B8"
                    });
            }

            if (_liveTimer != null)
            {
                _liveTimer.Interval =
                    requests > 0
                        ? TimeSpan.FromMilliseconds(500)
                        : TimeSpan.FromSeconds(2);
            }

            if (requests > 0 &&
                data.TryGetProperty(
                    "sessions", out var sessions) &&
                sessions.ValueKind ==
                    JsonValueKind.Array &&
                sessions.GetArrayLength() > 0)
            {
                var session = sessions
                    .EnumerateArray()
                    .OrderByDescending(s =>
                        LiveString(s, "status") ==
                            "Generating")
                    .ThenByDescending(s =>
                        LiveNumber(
                            s, "elapsed_seconds") ?? 0)
                    .First();

                ShowLiveSession(session, requests);
            }
            else
            {
                ShowLiveIdle(data);
            await RefreshLastMeasuredAsync();
            }
        }
        catch (Exception ex)
        {
            if (!CanRefreshLive())
                return;

            foreach (var value in _liveValues.Values)
                value.Text = "N/A";

            if (_liveStatus != null)
            {
                _liveStatus.Text = "Proxy unavailable";
                _liveStatus.Foreground =
                    LiveBrush("#EF4444");
            }

            if (_liveCalibration != null)
                _liveCalibration.Text =
                    "Calibration unavailable";

            if (_liveCalibrationBar != null)
                _liveCalibrationBar.Value = 0;

            if (_liveNote != null)
                _liveNote.Text = ex.Message;

            if (_liveTimer != null)
                _liveTimer.Interval =
                    TimeSpan.FromSeconds(5);
        }
        finally
        {
            _liveBusy = false;
        }
    }

    private void ShowLiveSession(
        JsonElement session, int requests)
    {
        SetLiveValue(
            "speed",
            LiveFormat(LiveNumber(
                session, "estimated_generation_speed"),
                "F2", " tok/s"));

        SetLiveValue(
            "average",
            LiveFormat(LiveNumber(
                session, "estimated_average_speed"),
                "F2", " tok/s"));

        SetLiveValue(
            "tokens",
            LiveFormat(LiveNumber(
                session, "estimated_output_tokens"),
                "N0"));

        SetLiveValue(
            "ttft",
            LiveFormat(LiveNumber(
                session, "ttft_seconds") * 1000,
                "F2", " ms"));

        SetLiveValue(
            "elapsed",
            LiveFormat(LiveNumber(
                session, "elapsed_seconds"),
                "F2", " s"));

        double? factor = LiveNumber(
            session, "calibration_factor");

        int samples = (int)(LiveNumber(
            session, "calibration_samples") ?? 0);

        string model = LiveString(
            session, "model");

        if (_liveCalibration != null)
        {
            _liveCalibration.Text =
                $"Model: {model} | " +
                $"Calibration: {samples}/20 | " +
                $"Factor: {LiveFormat(factor, "F6")} | " +
                (samples < 5
                    ? "Learning"
                    : samples < 20
                        ? "Calibrating"
                        : "Ready");
        }

        if (_liveCalibrationBar != null)
        {
            _liveCalibrationBar.Value =
                Math.Clamp(samples, 0, 20);
        }

        if (_liveNote != null)
        {
            _liveNote.Text =
                "Live token metrics are estimated. " +
                "Final metrics are provided by Ollama.";

            if (requests > 1)
            {
                _liveNote.Text +=
                    " Showing one active request.";
            }

            if (!factor.HasValue)
            {
                _liveNote.Text +=
                    " Waiting for calibration.";
            }
        }
    }

    private void ShowLiveIdle(JsonElement data)
    {
        SetLiveValue("speed", "--");
        SetLiveValue("average", "--");
        SetLiveValue("tokens", "--");
        SetLiveValue("ttft", "--");
        SetLiveValue("elapsed", "--");

        if (_liveCalibration != null)
        {
            _liveCalibration.Text =
                "Calibration: waiting for active request";
        }

        if (_liveCalibrationBar != null)
            _liveCalibrationBar.Value = 0;

        if (_liveNote == null)
            return;

        if (data.TryGetProperty(
                "last_completed", out var last) &&
            last.ValueKind == JsonValueKind.Object)
        {
            string status = LiveString(last, "status");

            _liveNote.Text =
                $"Last request: {status} | " +
                $"Ollama speed: {LiveFormat(
                    LiveNumber(last, "generation_speed"),
                    "F2", " tok/s")} | " +
                $"Output: {LiveFormat(
                    LiveNumber(last, "output_tokens"),
                    "N0")} | " +
                $"First output: {LiveFormat(
                    LiveNumber(last, "ttft_seconds") * 1000,
                    "F2", " ms")}";
        }
        else
        {
            _liveNote.Text =
                "Waiting for a new generation request.";
        }
    }
    private async Task RefreshLastMeasuredAsync() { if (_lastMeasuredGeneration == null || _closing || (DateTime.UtcNow - _lastMeasuredRefreshUtc).TotalSeconds < 5) return; _lastMeasuredRefreshUtc = DateTime.UtcNow; try { using var json = await GetAnalyticsJsonAsync("/monitor/last-measured"); var data = json.RootElement; var speed = LiveNumber(data, "generation_speed"); _lastMeasuredGeneration.Text = speed > 0 ? $"Last measured generation: {LiveString(data, "model")} | {LiveFormat(speed, "F2", " tok/s")} | {LocalTimestamp(data, "completed_at")}" : "Last measured generation: N/A"; } catch { _lastMeasuredGeneration.Text = "Last measured generation: N/A"; } }
}
