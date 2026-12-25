
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace OllamaMonitor;

public partial class MainWindow
{
    private bool _efficiencyInitialized;
    private bool _efficiencyBusy;

    private TabItem? _efficiencyTab;
    private ComboBox? _efficiencyPeriod;
    private TextBlock? _efficiencyStatus;
    private DispatcherTimer? _efficiencyTimer;

    private readonly Dictionary<string, TextBlock>
        _efficiencyValues = new();

    private void InitializeEfficiency()
    {
        if (_efficiencyInitialized)
            return;

        _efficiencyInitialized = true;

        var root = new StackPanel
        {
            Margin = new Thickness(6, 20, 6, 12)
        };

        var header = new DockPanel
        {
            Margin = new Thickness(6, 0, 6, 16)
        };

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };

        DockPanel.SetDock(controls, Dock.Right);

        _efficiencyPeriod = new ComboBox
        {
            Width = 140,
            Margin = new Thickness(0, 0, 10, 0)
        };

        foreach (var period in new[]
        {
            ("Last hour", 1),
            ("Last 24 hours", 24),
            ("Last 7 days", 168),
            ("Last 30 days", 720),
            ("Last 90 days", 2160)
        })
        {
            _efficiencyPeriod.Items.Add(
                new ComboBoxItem
                {
                    Content = period.Item1,
                    Tag = period.Item2
                });
        }

        _efficiencyPeriod.SelectedIndex = 1;

        var refresh = new Button
        {
            Content = "Refresh"
        };

        refresh.Click += async (_, _) =>
            await RefreshEfficiencyAsync();

        controls.Children.Add(_efficiencyPeriod);
        controls.Children.Add(refresh);

        header.Children.Add(controls);

        header.Children.Add(new TextBlock
        {
            Text = "Runtime & Energy Efficiency",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold
        });

        root.Children.Add(header);
	root.Children.Add(new TextBlock
{
    Text =
        "Resource saving mode: statistics are calculated " +
        "only while this tab is open and the window is visible. " +
        "Background data logging remains active.",

    Foreground = EfficiencyBrush("#4ADE80"),
    FontSize = 12,
    TextWrapping = TextWrapping.Wrap,
    Margin = new Thickness(6, 0, 6, 12)
});

        var grid = new
            System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = 3
        };

        AddEfficiencyMetric(
            grid, "monitored",
            "Monitored time", "#F1F5F9");

        AddEfficiencyMetric(
            grid, "active",
            "Active time", "#4ADE80");

        AddEfficiencyMetric(
            grid, "idle",
            "Idle time", "#94A3B8");

        AddEfficiencyMetric(
            grid, "unmonitored",
            "Unmonitored time", "#94A3B8");

        AddEfficiencyMetric(
            grid, "activity",
            "Model activity", "#4ADE80");

        AddEfficiencyMetric(
            grid, "request_active",
            "Recorded request time", "#60A5FA");

        AddEfficiencyMetric(
            grid, "energy",
            "Total GPU energy", "#F1F5F9");

        AddEfficiencyMetric(
            grid, "active_energy",
            "Active GPU energy", "#4ADE80");

        AddEfficiencyMetric(
            grid, "idle_energy",
            "Idle GPU energy", "#94A3B8");

        AddEfficiencyMetric(
            grid, "avg_power",
            "Average GPU power", "#FB923C");

        AddEfficiencyMetric(
            grid, "active_power",
            "Active GPU power", "#FB923C");

        AddEfficiencyMetric(
            grid, "idle_power",
            "Idle GPU power", "#FB923C");

        AddEfficiencyMetric(
            grid, "tokens_joule",
            "Tokens / Joule", "#A78BFA");

        AddEfficiencyMetric(
            grid, "tokens_wh",
            "Tokens / Wh", "#A78BFA");

        AddEfficiencyMetric(
            grid, "output_tokens",
            "Completed output tokens", "#F1F5F9");

        AddEfficiencyMetric(
            grid, "samples",
            "Hardware samples", "#60A5FA");

        AddEfficiencyMetric(
            grid, "power_coverage",
            "Power coverage", "#60A5FA");

        AddEfficiencyMetric(
            grid, "efficiency_coverage",
            "Request energy coverage", "#60A5FA");

        root.Children.Add(grid);

        _efficiencyStatus = new TextBlock
        {
            Text = "Waiting for efficiency data...",
            Foreground = EfficiencyBrush("#94A3B8"),
            Margin = new Thickness(6, 12, 6, 6),
            TextWrapping = TextWrapping.Wrap
        };

        root.Children.Add(_efficiencyStatus);

        root.Children.Add(new TextBlock
        {
            Text =
                "Energy values cover GPU only. " +
                "Monitoring gaps are excluded. " +
                "Active time includes request processing " +
                "and waiting. Efficiency is unavailable " +
                "when request energy coverage is incomplete.",

            Foreground = EfficiencyBrush("#64748B"),

            Margin = new Thickness(6, 4, 6, 12),

            TextWrapping = TextWrapping.Wrap
        });

        _efficiencyTab = new TabItem
        {
            Header = "Efficiency",

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility =
                    ScrollBarVisibility.Auto,

                Content = root
            }
        };

        MainTabs.Items.Add(_efficiencyTab);

        _efficiencyPeriod.SelectionChanged +=
            async (_, _) =>
            {
                if (MainTabs.SelectedItem ==
                    _efficiencyTab)
                {
                    await RefreshEfficiencyAsync();
                }
            };

        MainTabs.SelectionChanged += async (_, e) =>
        {
            if (ReferenceEquals(e.Source, MainTabs) &&
                MainTabs.SelectedItem == _efficiencyTab)
            {
                await RefreshEfficiencyAsync();
            }
        };

        _efficiencyTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(10)
        };

        _efficiencyTimer.Tick += async (_, _) =>
        {
            if (!_closing &&
                IsVisible &&
                WindowState != WindowState.Minimized &&
                MainTabs.SelectedItem == _efficiencyTab)
            {
                await RefreshEfficiencyAsync();
            }
        };

        _efficiencyTimer.Start();

        Closed += (_, _) =>
        {
            _efficiencyTimer?.Stop();
        };
    }

    private static Brush EfficiencyBrush(string color)
    {
        return (Brush)new BrushConverter()
            .ConvertFromString(color)!;
    }

    private void AddEfficiencyMetric(
        Panel parent,
        string key,
        string title,
        string color)
    {
        var stack = new StackPanel();

        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = EfficiencyBrush("#94A3B8"),
            FontSize = 14
        });

        var value = new TextBlock
        {
            Text = "--",
            Foreground = EfficiencyBrush(color),
            FontSize = 27,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        stack.Children.Add(value);

        _efficiencyValues[key] = value;

        parent.Children.Add(new Border
        {
            Background = EfficiencyBrush("#1B2028"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20),
            Margin = new Thickness(6),
            Child = stack
        });
    }

    private void SetEfficiencyValue(
        string key,
        string value)
    {
        if (_efficiencyValues.TryGetValue(
            key, out var text))
        {
            text.Text = value;
        }
    }

    private static string EfficiencyNumber(
        double? value,
        string format,
        string unit = "")
    {
        return value.HasValue
            ? value.Value.ToString(format) + unit
            : "N/A";
    }

    private static string EfficiencyDuration(
        double? seconds)
    {
        if (!seconds.HasValue ||
            !double.IsFinite(seconds.Value) ||
            seconds.Value < 0)
        {
            return "N/A";
        }

        if (seconds.Value < 60)
            return $"{seconds.Value:F2}s";

        var time = TimeSpan.FromSeconds(
            seconds.Value);

        if (time.TotalDays >= 1)
        {
            return $"{(int)time.TotalDays}d " +
                   $"{time.Hours}h " +
                   $"{time.Minutes}m";
        }

        if (time.TotalHours >= 1)
        {
            return $"{(int)time.TotalHours}h " +
                   $"{time.Minutes}m " +
                   $"{time.Seconds}s";
        }

        return $"{time.Minutes}m {time.Seconds}s";
    }

    private static double? EfficiencyPower(
        double? energyKwh,
        double? seconds)
    {
        if (!energyKwh.HasValue ||
            !seconds.HasValue ||
            seconds.Value <= 0)
        {
            return null;
        }

        return energyKwh.Value *
               3600000 / seconds.Value;
    }

    private async Task RefreshEfficiencyAsync()
    {
        if (_closing ||
            _efficiencyBusy ||
            _efficiencyPeriod == null || !CanRefreshVisibleWindow() || MainTabs.SelectedItem != _efficiencyTab)
        {
            return;
        }

        _efficiencyBusy = true;

        try
        {
            int hours =
                _efficiencyPeriod.SelectedItem
                    is ComboBoxItem item &&
                item.Tag is int period
                    ? period : 24;

            if (_efficiencyTimer != null)
                _efficiencyTimer.Interval = TimeSpan.FromSeconds(AdaptiveRefreshSeconds(hours));

            using var json =
                await GetAnalyticsJsonAsync(
                    $"/monitor/efficiency?hours={hours}");

            if (_closing)
                return;

            var data = json.RootElement;

            var monitored = ReadDouble(
                data, "monitored_seconds");

            var active = ReadDouble(
                data, "active_seconds");

            var idle = ReadDouble(
                data, "idle_seconds");

            var energy = ReadDouble(
                data, "gpu_energy_kwh");

            var activeEnergy = ReadDouble(
                data, "active_gpu_energy_kwh");

            var idleEnergy = ReadDouble(
                data, "idle_gpu_energy_kwh");

            var powerCoverage = ReadDouble(
                data, "power_coverage_percent");

            SetEfficiencyValue(
                "monitored",
                EfficiencyDuration(monitored));

            SetEfficiencyValue(
                "active",
                EfficiencyDuration(active));

            SetEfficiencyValue(
                "idle",
                EfficiencyDuration(idle));

            SetEfficiencyValue(
                "unmonitored",
                EfficiencyDuration(ReadDouble(
                    data, "unmonitored_seconds")));

            SetEfficiencyValue(
                "request_active",
                EfficiencyDuration(ReadDouble(
                    data, "request_active_seconds")));

            SetEfficiencyValue(
                "activity",
                EfficiencyNumber(ReadDouble(
                    data, "activity_percent"),
                    "F4", "%"));

            SetEfficiencyValue(
                "energy",
                EfficiencyNumber(
                    energy, "F6", " kWh"));

            SetEfficiencyValue(
                "active_energy",
                EfficiencyNumber(
                    activeEnergy, "F6", " kWh"));

            SetEfficiencyValue(
                "idle_energy",
                EfficiencyNumber(
                    idleEnergy, "F6", " kWh"));

            bool completePower =
                powerCoverage >= 99.999;

            SetEfficiencyValue(
                "avg_power",
                EfficiencyNumber(
                    completePower
                        ? EfficiencyPower(
                            energy, monitored)
                        : null,
                    "F2", " W"));

            SetEfficiencyValue(
                "active_power",
                EfficiencyNumber(
                    completePower
                        ? EfficiencyPower(
                            activeEnergy, active)
                        : null,
                    "F2", " W"));

            SetEfficiencyValue(
                "idle_power",
                EfficiencyNumber(
                    completePower
                        ? EfficiencyPower(
                            idleEnergy, idle)
                        : null,
                    "F2", " W"));

            SetEfficiencyValue(
                "tokens_joule",
                EfficiencyNumber(ReadDouble(
                    data, "tokens_per_joule"),
                    "F6", " tok/J"));

            SetEfficiencyValue(
                "tokens_wh",
                EfficiencyNumber(ReadDouble(
                    data, "tokens_per_wh"),
                    "N2", " tok/Wh"));

            SetEfficiencyValue(
                "output_tokens",
                ReadLong(data,
                    "completed_output_tokens")
                    .ToString("N0"));

            SetEfficiencyValue(
                "samples",
                ReadLong(data, "hardware_samples")
                    .ToString("N0"));

            SetEfficiencyValue(
                "power_coverage",
                EfficiencyNumber(
                    powerCoverage, "F2", "%"));

            SetEfficiencyValue(
                "efficiency_coverage",
                EfficiencyNumber(ReadDouble(
                    data, "efficiency_coverage_percent"),
                    "F2", "%"));

            if (_efficiencyStatus != null)
            {
                _efficiencyStatus.Text =
                    $"Updated: {DateTime.Now:HH:mm:ss}" +
                    $" | Period: {hours} hours" +
                    $" | Auto refresh: {AdaptiveRefreshSeconds(hours)} seconds";

                _efficiencyStatus.Foreground =
                    EfficiencyBrush("#94A3B8");
            }
        }
        catch (Exception ex)
        {
            if (!_closing &&
                _efficiencyStatus != null)
            {
                foreach (var value in
                    _efficiencyValues.Values)
                {
                    value.Text = "N/A";
                }

                _efficiencyStatus.Text =
                    "Efficiency error: " + ex.Message;

                _efficiencyStatus.Foreground =
                    EfficiencyBrush("#EF4444");
            }
        }
        finally
        {
            _efficiencyBusy = false;
        }
    }
}



