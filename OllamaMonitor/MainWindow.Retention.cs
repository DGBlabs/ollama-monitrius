
using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OllamaMonitor;

public partial class MainWindow
{
    private bool _retentionInitialized;
    private bool _retentionBusy;
    private bool? _retentionEnabled;

    private Button _retentionButton = null!;
    private TextBlock _retentionDescription = null!;

    private void InitializeRetention()
    {
        if (_retentionInitialized)
            return;

        if (MainTabs.Items[1] is not TabItem tab ||
            tab.Content is not Grid grid ||
            grid.Children[0] is not DockPanel header)
            return;

        _retentionInitialized = true;

        var container = new StackPanel();

        var panel = new Border
        {
            Background = RetentionBrush("#1B2028"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 14)
        };

        var layout = new DockPanel();

        _retentionButton = new Button
        {
            Content = "Checking...",
            Width = 90,
            Height = 36,
            IsEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0)
        };

        DockPanel.SetDock(
            _retentionButton, Dock.Right);

        layout.Children.Add(_retentionButton);

        var labels = new StackPanel();

        labels.Children.Add(new TextBlock
        {
            Text = "Automatic history cleanup",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = RetentionBrush("#F1F5F9")
        });

        _retentionDescription = new TextBlock
        {
            Text = "Checking retention settings...",
            Foreground = RetentionBrush("#94A3B8"),
            Margin = new Thickness(0, 5, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        labels.Children.Add(_retentionDescription);
        layout.Children.Add(labels);

        panel.Child = layout;

        grid.Children.Remove(header);

        container.Children.Add(header);
        container.Children.Add(panel);

        Grid.SetRow(container, 0);
        grid.Children.Insert(0, container);

        _retentionButton.Click += async (_, _) =>
        {
            await ToggleRetentionAsync();
        };

        MainTabs.SelectionChanged += async (_, e) =>
        {
            if (ReferenceEquals(e.Source, MainTabs) &&
                MainTabs.SelectedIndex == 1)
            {
                await RefreshRetentionAsync();
            }
        };

        HistoryRefresh.Click += async (_, _) =>
        {
            await RefreshRetentionAsync();
        };
    }

    private async Task RefreshRetentionAsync()
    {
        if (_connectionChanging || _retentionBusy || _closing)
            return;

        if (_connectionChanging) return; _retentionBusy = true;
        _retentionButton.IsEnabled = false;

        try
        {
            using var document =
                await GetAnalyticsJsonAsync(
                    "/monitor/retention");

            _retentionEnabled = document.RootElement
                .GetProperty("enabled")
                .GetBoolean();

            UpdateRetentionDisplay();
        }
        catch
        {
            ShowRetentionUnavailable();
        }
        finally
        {
            _retentionBusy = false;
            _retentionButton.IsEnabled = true;
        }
    }

    private async Task ToggleRetentionAsync()
    {
        if (_connectionChanging || _retentionBusy || _closing)
            return;

        if (_retentionEnabled is null)
        {
            await RefreshRetentionAsync();
            return;
        }

        bool enable = !_retentionEnabled.Value;

        if (enable)
        {
            var result = MessageBox.Show(
                this,
                "Automatic cleanup will permanently delete " +
                "request history and hardware samples " +
                "older than 90 days during the next " +
                "scheduled cleanup.\n\n" +
                "Do you want to enable automatic cleanup?",
                "Enable automatic cleanup",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (result != MessageBoxResult.Yes)
                return;
        }

        if (_connectionChanging) return; _retentionBusy = true;
        _retentionButton.IsEnabled = false;
        _retentionButton.Content = "Saving...";

        try
        {
            string json = JsonSerializer.Serialize(new
            {
                enabled = enable,
                confirmed = enable
            });

            using var content = new StringContent(
                json,
                Encoding.UTF8,
                "application/json");

            using var response =
                await _analyticsHttp.PostAsync(
                    $"{ConnectionContext.Current.ProxyUrl}/monitor/retention",
                    content);

            response.EnsureSuccessStatusCode();

            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync());

            _retentionEnabled = document.RootElement
                .GetProperty("enabled")
                .GetBoolean();

            UpdateRetentionDisplay();
        }
        catch (Exception ex)
        {
            ShowRetentionUnavailable();

            if (!_closing)
            {
                MessageBox.Show(
                    this,
                    "Unable to confirm retention settings.\n\n" +
                    ex.Message,
                    "Retention settings",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            _retentionBusy = false;
            _retentionButton.IsEnabled = true;
        }
    }

    private void UpdateRetentionDisplay()
    {
        bool enabled = _retentionEnabled == true;

        _retentionButton.Content =
            enabled ? "ON" : "OFF";

        _retentionButton.Background = RetentionBrush(
            enabled ? "#15803D" : "#475569");

        _retentionButton.Foreground = Brushes.White;

        _retentionDescription.Text = enabled
            ? "Retention period: 90 days. Cleanup runs daily."
            : "Unlimited retention. Database size will increase over time.";

        _retentionDescription.Foreground = RetentionBrush(
            enabled ? "#94A3B8" : "#FBBF24");
    }

    private void ShowRetentionUnavailable()
    {
        _retentionEnabled = null;

        _retentionButton.Content = "Retry";
        _retentionButton.Background =
            RetentionBrush("#475569");

        _retentionDescription.Text =
            "Unable to read settings. Check the proxy connection.";

        _retentionDescription.Foreground =
            RetentionBrush("#F87171");
    }

    private static SolidColorBrush RetentionBrush(
        string color)
    {
        return new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(color));
    }
}
