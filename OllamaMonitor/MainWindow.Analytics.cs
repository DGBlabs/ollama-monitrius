
using System;
using System.Data;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace OllamaMonitor;

public partial class MainWindow
{
    private readonly HttpClient _analyticsHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private bool _historyBusy; private bool _exportBusy;
    private bool _analyticsBusy;
    private bool _analyticsInitialized;

    private void InitializeAnalytics()
    {
        if (_analyticsInitialized)
            return;

        _analyticsInitialized = true; InitializeCharts(); InitializeAutoRefresh();

        HistoryRefresh.Click += async (_, _) =>
            await RefreshHistoryAsync();

        AnalyticsRefresh.Click += async (_, _) =>
            await RefreshAnalyticsAsync();

        HistoryPeriod.SelectionChanged += async (_, _) =>
            await RefreshHistoryAsync();

        AnalyticsPeriod.SelectionChanged += async (_, _) =>
            await RefreshAnalyticsAsync();

        ExportCsv.Click += async (_, _) =>
            await ExportHistoryAsync();

        MainTabs.SelectionChanged += async (_, e) =>
        {
            if (!ReferenceEquals(e.Source, MainTabs))
                return;

            if (MainTabs.SelectedIndex == 1)
                await RefreshHistoryAsync();

            if (MainTabs.SelectedIndex == 2)
                await RefreshAnalyticsAsync();
        };

        Closed += (_, _) => _analyticsHttp.Dispose();
    }

    private static int SelectedHours(ComboBox combo)
    {
        if (combo.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out int hours))
        {
            return Math.Clamp(hours, 1, 2160);
        }

        return 24;
    }

    private async Task<JsonDocument> GetAnalyticsJsonAsync(
        string endpoint)
    {
        var response = await _analyticsHttp.GetStringAsync(
            (ConnectionContext.Current.ProxyUrl + endpoint));

        return JsonDocument.Parse(response);
    }

    private async Task RefreshHistoryAsync()
    {
        if (_historyBusy || !CanRefreshVisibleWindow() || MainTabs.SelectedIndex != 1)
            return;

        _historyBusy = true;
        HistoryRefresh.IsEnabled = false;
        HistoryPeriod.IsEnabled = false;
        HistoryStatus.Text = "Loading history...";

        try
        {
            int hours = SelectedHours(HistoryPeriod);

            using var json = await GetAnalyticsJsonAsync(
                $"/monitor/history?hours={hours}&limit=2000");

            if (_closing)
                return;

            var table = new DataTable();

            table.Columns.Add("ID", typeof(long));
            table.Columns.Add("Started", typeof(string));
            table.Columns.Add("Model", typeof(string));
            table.Columns.Add("Status", typeof(string));
            table.Columns.Add("Input", typeof(long));
            table.Columns.Add("Output", typeof(long));
            table.Columns.Add("Total", typeof(long));
            table.Columns.Add("Cached", typeof(long));
            table.Columns.Add("PromptSpeed", typeof(double));
            table.Columns.Add("GenerationSpeed", typeof(double));
            table.Columns.Add("TTFT_ms", typeof(double)); table.Columns.Add("Duration (s)", typeof(double));
            table.Columns.Add("Endpoint", typeof(string));

            foreach (var item in json.RootElement.EnumerateArray())
            {
                table.Rows.Add(
                    ReadLong(item, "id"),
                    LocalTimestamp(item, "started_at"),
                    ReadString(item, "model"),
                    ReadString(item, "status"),
                    ReadLong(item, "prompt_tokens"),
                    ReadLong(item, "output_tokens"),
                    ReadLong(item, "total_tokens"),
                    ReadLong(item, "cached_tokens"),
                    (ReadDouble(item, "prompt_speed") is double ps && double.IsFinite(ps) && ps > 0 ? TableNumber(item, "prompt_speed") : DBNull.Value),
                    (ReadLong(item, "output_tokens") > 1 && ReadDouble(item, "generation_speed") is double gs && double.IsFinite(gs) && gs > 0 ? TableNumber(item, "generation_speed") : DBNull.Value),
                    (ReadDouble(item, "ttft_seconds") is double ttft ? (object)Math.Round(ttft * 1000, 2) : DBNull.Value), TableNumber(item, "elapsed_seconds"),
                    ReadString(item, "endpoint")
                );
            }

            HistoryGrid.ItemsSource = table.DefaultView;

            HistoryStatus.Text =
                $"{table.Rows.Count:N0} requests | " +
                $"Last update: {DateTime.Now:HH:mm:ss}";

            if (table.Rows.Count == 2000)
                HistoryStatus.Text += " | Display limit reached";
        }
        catch (Exception ex)
        {
            if (!_closing)
                HistoryStatus.Text = "History error: " + ex.Message;
        }
        finally
        {
            _historyBusy = false;

            if (!_closing)
            {
                HistoryRefresh.IsEnabled = true;
                HistoryPeriod.IsEnabled = true;
            }
        }
    }

    private async Task RefreshAnalyticsAsync()
    {
        if (_analyticsBusy || !CanRefreshVisibleWindow() || MainTabs.SelectedIndex != 2)
            return;

        _analyticsBusy = true;
        AnalyticsRefresh.IsEnabled = false;
        AnalyticsPeriod.IsEnabled = false;
        AnalyticsStatus.Text = "Loading analytics...";

        try
        {
            int hours = SelectedHours(AnalyticsPeriod);

            using var analytics = await GetAnalyticsJsonAsync(
                $"/monitor/analytics?hours={hours}");

            using var hardware = await GetAnalyticsJsonAsync(
                $"/monitor/hardware/summary?hours={hours}");

            if (_closing)
                return;

            var a = analytics.RootElement;
            var h = hardware.RootElement;

            AnalyticsRequests.Text =
                ReadLong(a, "total_requests").ToString("N0");

            AnalyticsSuccess.Text =
                Metric(a, "success_percent", "%");

            AnalyticsTokens.Text =
                ReadLong(a, "total_tokens").ToString("N0");

            AnalyticsGeneration.Text =
                Metric(a, "avg_generation_speed", "tok/s");

            AnalyticsPrompt.Text =
                Metric(a, "avg_prompt_speed_uncached", "tok/s"); AnalyticsPrompt.ToolTip = $"Cached prompt speed: {Metric(a, "avg_prompt_speed_cached", "tok/s")}";

            double seconds =
                ReadDouble(a, "request_seconds") ?? 0;

            var duration = TimeSpan.FromSeconds(
                Math.Max(0, seconds));

            AnalyticsDuration.Text =
                duration.TotalHours >= 1
                ? $"{(long)duration.TotalHours}h {duration.Minutes}m"
                : duration.TotalMinutes >= 1
                    ? $"{duration.Minutes}m {duration.Seconds}s"
                    : $"{seconds:F2} s";

            TtftSummary.Text = $"Average: {Metric(a, "avg_ttft_ms", "ms")} | Min: {Metric(a, "min_ttft_ms", "ms")} | Max: {Metric(a, "max_ttft_ms", "ms")} | Samples: {ReadLong(a, "ttft_samples"):N0}"; GenerationSummary.Text =
                $"Min: {Metric(a, "min_generation_speed", "tok/s")} | " +
                $"Max: {Metric(a, "max_generation_speed", "tok/s")} | Samples: {ReadLong(a, "generation_speed_samples"):N0} | End-to-end: {Metric(a, "avg_end_to_end_speed", "tok/s")} | Cached prompt: {Metric(a, "avg_prompt_speed_cached", "tok/s")}";

            TemperatureSummary.Text =
                $"Average: {Metric(h, "avg_gpu_temperature", "°C")} | " +
                $"Maximum: {Metric(h, "max_gpu_temperature", "°C")}";

            PowerSummary.Text =
                $"Average: {Metric(h, "avg_gpu_power", "W")} | " +
                $"Maximum: {Metric(h, "max_gpu_power", "W")}";

            AnalyticsStatus.Text =
                $"Completed: {ReadLong(a, "completed_requests"):N0} | " +
                $"Cancelled: {ReadLong(a, "cancelled_requests"):N0} | " +
                $"Failed: {ReadLong(a, "failed_requests"):N0} | " +
                $"Hardware samples: {ReadLong(h, "samples"):N0} | " +
                $"Updated: {DateTime.Now:HH:mm:ss}"; await RefreshChartsAsync(hours);
        }
        catch (Exception ex)
        {
            if (!_closing)
                AnalyticsStatus.Text =
                    "Analytics error: " + ex.Message;
        }
        finally
        {
            _analyticsBusy = false;

            if (!_closing)
            {
                AnalyticsRefresh.IsEnabled = true;
                AnalyticsPeriod.IsEnabled = true;
            }
        }
    }

    private async Task ExportHistoryAsync()
    {
        if (_closing || _connectionChanging || _exportBusy)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Export Ollama request history",
            Filter = "CSV files (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = $"ollama-history-{DateTime.Now:yyyy-MM-dd-HHmmss}.csv"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        if (_connectionChanging) return; _exportBusy = true; ExportCsv.IsEnabled = false;

        try
        {
            int hours = SelectedHours(HistoryPeriod);

            var data = await _analyticsHttp.GetByteArrayAsync(
                $"{ConnectionContext.Current.ProxyUrl}/monitor/export?hours={hours}");

            await File.WriteAllBytesAsync(
                dialog.FileName, data);

            if (!_closing)
                HistoryStatus.Text =
                    "CSV exported: " + dialog.FileName;
        }
        catch (Exception ex)
        {
            if (!_closing)
                MessageBox.Show(
                    this,
                    ex.Message,
                    "Export error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
        }
        finally
        {
            _exportBusy = false; if (!_closing)
                ExportCsv.IsEnabled = true;
        }
    }

    private static string ReadString(
        JsonElement root,
        string property)
    {
        if (root.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? "";
        }

        return "";
    }

    private static string LocalTimestamp(
        JsonElement root,
        string property)
    {
        var text = ReadString(root, property);

        return DateTimeOffset.TryParse(text, out var time)
            ? time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")
            : text;
    }

    private static object TableNumber(
        JsonElement root,
        string property)
    {
        var number = ReadDouble(root, property);

        return number.HasValue
            ? (object)Math.Round(number.Value, 2)
            : DBNull.Value;
    }

    private static string Metric(
        JsonElement root,
        string property,
        string unit)
    {
        var value = ReadDouble(root, property);

        return value.HasValue
            ? $"{value.Value:N2} {unit}"
            : "N/A";
    }
}
