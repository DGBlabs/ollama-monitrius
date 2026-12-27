using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;


namespace OllamaMonitor;

public partial class MainWindow : Window
{
    

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(2)
    };

    private readonly DispatcherTimer _timer = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };

    private bool _updating;
    private bool _monitorLoaded;
    private bool _refreshPending;
    private bool _closing;
    private bool _unloading;
    private string? _loadedModel;
    private int _contextCapacity;
    private string? _contextStatsModel;
    private string? _contextStatsStatus;
    private long _contextInput, _contextOutput, _contextCached;
    private bool _contextStatsAvailable;

    public MainWindow()
    {
        InitializeComponent(); InitializeAnalytics(); InitializeEfficiency(); InitializeLive(); InitializeRetention(); InitializeProxy();

        Loaded += OnLoaded;
        Closed += OnClosed;
        UnloadButton.Click += OnUnloadModel;
        InitializeTray();

        _timer.Tick += async (_, _) => await RefreshAsync();
        StateChanged += async (_, _) => await UpdateMonitorScheduleAsync();
        IsVisibleChanged += async (_, _) => await UpdateMonitorScheduleAsync();
        MainTabs.SelectionChanged += async (_, e) =>
        {
            if (ReferenceEquals(e.Source, MainTabs))
                await UpdateMonitorScheduleAsync();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _monitorLoaded = true;
        await UpdateMonitorScheduleAsync();
    }

    private async Task UpdateMonitorScheduleAsync()
    {
        if (!_monitorLoaded || _closing)
            return;

        _timer.Stop();
        if (!CanRefreshVisibleWindow())
            return;

        _timer.Interval = TimeSpan.FromSeconds(
            MainTabs.SelectedIndex == 0 ? 1 : 5);
        _timer.Start();
        if (_updating)
        {
            _refreshPending = true;
            return;
        }
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_updating || !_monitorLoaded || !CanRefreshVisibleWindow())
            return;

        _updating = true;

        try
        {
            await RefreshProxyHeaderAsync(); if (MainTabs.SelectedIndex != 0)
            {
                await UpdateOllamaAsync(statusOnly: true); await RefreshProxyAsync();
                return;
            }

            string? hardwareError = null;

            try
            {
                await UpdateHardwareAsync();
            }
            catch (Exception ex)
            {
                hardwareError = ex.Message;
            }

            if (!CanRefreshVisibleWindow() || MainTabs.SelectedIndex != 0)
                return;

            await Task.WhenAll(
                UpdateOllamaAsync(),
                UpdatePerformanceAsync());

            if (!_closing)
                UpdateContextDisplay();

            if (!_closing)
            {
                LastUpdate.Text = hardwareError == null
                    ? "Last update: " +
                      DateTime.Now.ToString("HH:mm:ss")
                    : "Hardware error: " + hardwareError;
            }
        }
        catch (Exception ex)
        {
            if (!_closing)
                LastUpdate.Text = ex.Message;
        }
        finally
        {
            _updating = false;
            if (_refreshPending)
            {
                _refreshPending = false;
                if (CanRefreshVisibleWindow())
                    await RefreshAsync();
            }
            
        }
    }

    private async Task UpdateOllamaAsync(bool statusOnly = false)
    {
        try
        {
            var response = await _http.GetStringAsync(
                $"{ConnectionContext.Current.OllamaUrl}/api/ps");

            using var json = JsonDocument.Parse(response);

            if (_closing)
                return;

            var models =
                json.RootElement.GetProperty("models");

            OllamaStatus.Text = "● Ollama Online";
            OllamaStatus.Foreground = Brushes.LightGreen;

            if (statusOnly)
                return;

            if (models.GetArrayLength() == 0)
            {
                ResetModel("No model loaded");
                return;
            }

            var model = models[0];

            _loadedModel =
                model.GetProperty("name").GetString();

            var size =
                model.GetProperty("size").GetInt64();

            var vram =
                model.GetProperty("size_vram").GetInt64();

            var context = model.TryGetProperty(
                "context_length",
                out var contextValue)
                ? contextValue.GetInt32()
                : 0;

            var runner = model.TryGetProperty(
                "runner",
                out var runnerValue)
                ? runnerValue.GetString()
                : "Unknown";

            var gpuPercent = size > 0
                ? (double)vram / size * 100
                : 0;

            var quantization = "";

            if (model.TryGetProperty(
                    "details", out var details)
                && details.TryGetProperty(
                    "quantization_level", out var quant))
            {
                quantization = quant.GetString() ?? "";
            }

            ModelName.Text = _loadedModel;

            ModelDetails.Text =
                $"Size: {size / 1e9:F2} GB | " +
                $"GPU offload: {gpuPercent:F0}% | " +
                $"{quantization} | {runner}";

            _contextCapacity = context;

            ContextDetails.Text = context > 0
                ? $"Context capacity: {context:N0} tokens"
                : "Context capacity: N/A";

            UnloadButton.IsEnabled = !_unloading;
        }
        catch
        {
            if (_closing)
                return;

            OllamaStatus.Text = "● Ollama Offline";
            OllamaStatus.Foreground = Brushes.IndianRed;

            if (!statusOnly)
                ResetModel("Ollama unavailable");
        }
    }

    private async Task UpdatePerformanceAsync()
    {
        try
        {
            var response = await _http.GetStringAsync(
                $"{ConnectionContext.Current.ProxyUrl}/monitor/stats");

            using var json = JsonDocument.Parse(response);

            var root = json.RootElement;

            if (_closing)
                return;

            var status = root.TryGetProperty(
                "status", out var state)
                ? state.GetString()
                : "Unknown";

            var input = ReadLong(root, "promptTokens");
            var output = ReadLong(root, "outputTokens");
            var total = ReadLong(root, "totalTokens");
            var cached = ReadLong(root, "cachedTokens");

            _contextStatsModel = root.TryGetProperty("model", out var statsModel)
                && statsModel.ValueKind == JsonValueKind.String
                ? statsModel.GetString() : null;
            _contextStatsStatus = status;
            _contextInput = input;
            _contextOutput = output;
            _contextCached = cached;
            _contextStatsAvailable = true;

            var elapsed = ReadDouble(
                root, "elapsedSeconds") ?? 0;

            var generation = ReadDouble(
                root, "generationTokensPerSecond");

            var prompt = ReadDouble(
                root, "promptTokensPerSecond");

            GenerationSpeed.Text = generation.HasValue && generation.Value > 0 && output > 1
                ? $"{generation.Value:F2} tok/s"
                : "N/A";

            PromptSpeed.Text = prompt.HasValue && prompt.Value > 0
                ? $"{prompt.Value:F2} tok/s"
                : "N/A";

            GenerationSpeed.ToolTip =
                $"Status: {status}\n" +
                $"Output tokens: {output:N0}\n" +
                $"Total tokens: {total:N0}\n" +
                $"Request duration: {elapsed:F2} s\n" +
                "Speed reported by Ollama";

            PromptSpeed.ToolTip =
                $"Status: {status}\n" +
                $"Input tokens: {input:N0}\n" +
                $"Cached tokens: {cached:N0}\n" +
                "Speed reported by Ollama";

            await RefreshMeasuredSpeedAsync(GenerationSpeed.Text == "N/A", PromptSpeed.Text == "N/A");

            if (status == "Processing")
            {
                GenerationSpeed.Foreground =
                    Brushes.Gold;

                PromptSpeed.Foreground =
                    Brushes.Gold;
            }
            else
            {
                GenerationSpeed.Foreground =
                    new SolidColorBrush(
                        Color.FromRgb(74, 222, 128));

                PromptSpeed.Foreground =
                    new SolidColorBrush(
                        Color.FromRgb(96, 165, 250));
            }
        }
        catch
        {
            if (_closing)
                return;

            _contextStatsAvailable = false;
            GenerationSpeed.Text = "-- tok/s";
            PromptSpeed.Text = "-- tok/s";

            GenerationSpeed.ToolTip =
                "Proxy unavailable";

            PromptSpeed.ToolTip =
                "Proxy unavailable";
        }
    }

    private void UpdateContextDisplay()
    {
        ContextUsage.Text = "-- %";
        ContextBar.Value = 0;
        ContextUsage.Foreground = ContextBar.Foreground = Brushes.LightGray;
        ContextTokens.Text = "Used: -- | Available: --";
        ContextBreakdown.Text = "Input: -- | Output: -- | Cached: --";

        if (_contextCapacity <= 0 || string.IsNullOrEmpty(_loadedModel))
        {
            ContextNote.Text = "No loaded model or context capacity unavailable.";
            return;
        }
        if (!_contextStatsAvailable)
        {
            ContextNote.Text = "Proxy unavailable.";
            return;
        }
        if (!string.Equals(_loadedModel, _contextStatsModel, StringComparison.OrdinalIgnoreCase))
        {
            ContextNote.Text = "Waiting for statistics for the loaded model.";
            return;
        }
        if (_contextStatsStatus != "Completed" || _contextInput <= 0 || _contextOutput < 0)
        {
            ContextNote.Text = _contextStatsStatus == "Processing"
                ? "Processing - waiting for final token counts."
                : "Waiting for completed request statistics.";
            return;
        }

        double used = (double)_contextInput + _contextOutput;
        double percent = used / _contextCapacity * 100;
        double available = Math.Max(0, _contextCapacity - used);
        var color = percent >= 85 ? Color.FromRgb(239, 68, 68)
            : percent >= 70 ? Color.FromRgb(234, 179, 8)
            : Color.FromRgb(74, 222, 128);
        var brush = new SolidColorBrush(color);
        ContextUsage.Foreground = ContextBar.Foreground = brush;
        ContextUsage.Text = $"{percent:F1}%";
        ContextBar.Value = Math.Clamp(percent, 0, 100);
        ContextTokens.Text = $"Used: {used:N0} / {_contextCapacity:N0} | Available: {available:N0} tokens";
        ContextBreakdown.Text = $"Input: {_contextInput:N0} | Output: {_contextOutput:N0} | Cached: {_contextCached:N0}";
        ContextNote.Text = percent > 100
            ? "Reported token total exceeds capacity; context may have shifted or been truncated."
            : "Last completed request estimate; not live KV-cache occupancy.";
    }

    private static long ReadLong(
        JsonElement root,
        string property)
    {
        return root.TryGetProperty(
                   property, out var value)
               && value.ValueKind == JsonValueKind.Number
               && value.TryGetInt64(out var result)
            ? result
            : 0;
    }

    private static double? ReadDouble(
        JsonElement root,
        string property)
    {
        return root.TryGetProperty(
                   property, out var value)
               && value.ValueKind == JsonValueKind.Number
               && value.TryGetDouble(out var result)
               && double.IsFinite(result)
            ? result
            : null;
    }

    private void ResetModel(string message)
    {
        _loadedModel = null;
        _contextCapacity = 0;

        ModelName.Text = message;
        ModelDetails.Text =
            "Size: -- | GPU offload: --";

        ContextDetails.Text =
            "Context capacity: --";

        UnloadButton.IsEnabled = false;
    }

    private async void OnUnloadModel(
        object sender,
        RoutedEventArgs e)
    {
        var model = _loadedModel;

        if (_connectionChanging || string.IsNullOrEmpty(model) || _unloading)
            return;

        var confirmation = MessageBox.Show(
            "Unload the model? Active AI requests may be interrupted.",
            "Ollama Monitrius",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (_connectionChanging || confirmation != MessageBoxResult.Yes)
            return;

        _unloading = true;
        UnloadButton.IsEnabled = false;

        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                model,
                keep_alive = 0,
                stream = false
            });

            using var content = new StringContent(
                payload,
                Encoding.UTF8,
                "application/json");

            using var response = await _http.PostAsync(
                $"{ConnectionContext.Current.OllamaUrl}/api/generate", content);

            response.EnsureSuccessStatusCode();

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            if (!_closing)
                MessageBox.Show(ex.Message, "Unload error");
        }
        finally
        {
            _unloading = false;

            if (!_closing)
            {
                UnloadButton.IsEnabled =
                    !string.IsNullOrEmpty(_loadedModel);
            }
        }
    }

    private void OnSupportClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.ContextMenu is { } menu)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnSupportKoFi(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://ko-fi.com/dgb_labs",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this,
                "Could not open the support page.\nhttps://ko-fi.com/dgb_labs\n\n" + ex.Message,
                "Ollama Monitrius", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnClosed(
        object? sender,
        EventArgs e)
    {
        _closing = true;

        _timer.Stop();
        _http.Dispose();

        
    }
}
