
using System;
using System.Windows;
using System.Windows.Threading;

namespace OllamaMonitor;

public partial class MainWindow
{
    private DispatcherTimer? _autoRefreshTimer;

    private bool _autoRefreshBusy; private bool _connectionChanging;

    private DateTime _lastHistoryRefresh =
        DateTime.MinValue;

    private DateTime _lastAnalyticsRefresh =
        DateTime.MinValue;

    private static int AdaptiveRefreshSeconds(int hours)
    {
        return hours switch
        {
            <= 24 => 10,
            <= 168 => 30,
            <= 720 => 60,
            _ => 120
        };
    }

    private static int HistoryRefreshSeconds(int hours)
    {
        return hours switch
        {
            <= 24 => 5,
            <= 168 => 15,
            <= 720 => 30,
            _ => 60
        };
    }

    private bool CanRefreshVisibleWindow()
    {
        return !_connectionChanging && !_closing &&
               IsVisible &&
               WindowState != WindowState.Minimized;
    }

    private void InitializeAutoRefresh()
    {
        if (_autoRefreshTimer != null)
            return;

        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };

        _autoRefreshTimer.Tick += AutoRefreshTick;

        StateChanged += (_, _) =>
            UpdateAutoRefreshState();

        IsVisibleChanged += (_, _) =>
            UpdateAutoRefreshState();

        MainTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, MainTabs))
                return;

            var now = DateTime.UtcNow;

            if (MainTabs.SelectedIndex == 1)
                _lastHistoryRefresh = now;

            if (MainTabs.SelectedIndex == 2)
                _lastAnalyticsRefresh = now;

            UpdateAutoRefreshState();
        };

        HistoryPeriod.SelectionChanged += (_, _) =>
        {
            _lastHistoryRefresh = DateTime.UtcNow;
        };

        AnalyticsPeriod.SelectionChanged += (_, _) =>
        {
            _lastAnalyticsRefresh = DateTime.UtcNow;
        };

        HistoryRefresh.Click += (_, _) =>
        {
            _lastHistoryRefresh = DateTime.UtcNow;
        };

        AnalyticsRefresh.Click += (_, _) =>
        {
            _lastAnalyticsRefresh = DateTime.UtcNow;
        };

        Closed += (_, _) =>
        {
            _autoRefreshTimer?.Stop();
        };

        UpdateAutoRefreshState();
    }

    private void UpdateAutoRefreshState()
    {
        if (_autoRefreshTimer == null)
            return;

        bool required =
            CanRefreshVisibleWindow() &&
            MainTabs.SelectedIndex is 1 or 2;

        if (required)
        {
            if (!_autoRefreshTimer.IsEnabled)
                _autoRefreshTimer.Start();
        }
        else
        {
            _autoRefreshTimer.Stop();
        }
    }

    private async void AutoRefreshTick(
        object? sender,
        EventArgs e)
    {
        if (!CanRefreshVisibleWindow() ||
            _autoRefreshBusy)
        {
            return;
        }

        _autoRefreshBusy = true;

        try
        {
            var now = DateTime.UtcNow;

            switch (MainTabs.SelectedIndex)
            {
                case 1:

                    int historySeconds =
                        HistoryRefreshSeconds(
                            SelectedHours(HistoryPeriod));

                    if (!_historyBusy &&
                        now - _lastHistoryRefresh >=
                        TimeSpan.FromSeconds(historySeconds))
                    {
                        _lastHistoryRefresh = now;

                        await RefreshHistoryAsync();
                    }

                    break;

                case 2:

                    int analyticsSeconds =
                        AdaptiveRefreshSeconds(
                            SelectedHours(AnalyticsPeriod));

                    if (!_analyticsBusy &&
                        now - _lastAnalyticsRefresh >=
                        TimeSpan.FromSeconds(analyticsSeconds))
                    {
                        _lastAnalyticsRefresh = now;

                        await RefreshAnalyticsAsync();
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Auto refresh error: {ex.Message}");
            }
        }
        finally
        {
            _autoRefreshBusy = false;
        }
    }
}
