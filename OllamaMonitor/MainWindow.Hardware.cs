
using System;
using System.Text.Json;
using System.Threading.Tasks;

namespace OllamaMonitor;

public partial class MainWindow
{
    private async Task UpdateHardwareAsync()
    {
        if (_closing ||
            !IsVisible ||
            WindowState == System.Windows.WindowState.Minimized ||
            MainTabs.SelectedIndex != 0)
        {
            return;
        }

        var response = await _http.GetStringAsync(
            $"{ConnectionContext.Current.ProxyUrl}/monitor/hardware/current");

        using var document = JsonDocument.Parse(response);

        if (_closing)
            return;

        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            ResetHardwareDisplay();
            throw new InvalidOperationException(
                "Waiting for hardware data");
        }

        if (!root.TryGetProperty("timestamp", out var timestamp) ||
            !timestamp.TryGetDateTimeOffset(out var sampledAt) ||
            DateTimeOffset.UtcNow - sampledAt > TimeSpan.FromSeconds(15))
        {
            ResetHardwareDisplay();
            throw new InvalidOperationException(
                "Hardware data is stale");
        }

        CpuName.Text = HardwareText(root, "cpuName");
        GpuName.Text = HardwareText(root, "gpuName");

        var cpuLoad = ReadDouble(root, "cpuLoad");
        var cpuTemp = ReadDouble(root, "cpuTemperature");
        var cpuClock = ReadDouble(root, "cpuClockMhz");

        CpuUsage.Text = HardwareFormat(cpuLoad, "%");

        CpuBar.Value = Math.Clamp(
            cpuLoad ?? 0, 0, 100);

        CpuDetails.Text =
            $"Temperature: {HardwareFormat(cpuTemp, "В°C")} | " +
            $"Max clock: {HardwareFormat(cpuClock, "MHz", "F0")}";

        var gpuLoad = ReadDouble(root, "gpuLoad");
        var gpuTemp = ReadDouble(root, "gpuTemperature");
        var gpuPower = ReadDouble(root, "gpuPowerWatts");
        var gpuClock = ReadDouble(root, "gpuClockMhz");

        GpuUsage.Text = HardwareFormat(gpuLoad, "%");

        GpuBar.Value = Math.Clamp(
            gpuLoad ?? 0, 0, 100);

        GpuDetails.Text =
            $"Temp: {HardwareFormat(gpuTemp, "В°C")} | " +
            $"Power: {HardwareFormat(gpuPower, "W")} | " +
            $"Clock: {HardwareFormat(gpuClock, "MHz", "F0")}";

        var vramUsed = ReadDouble(root, "vramUsedGb");
        var vramTotal = ReadDouble(root, "vramTotalGb");

        if (vramUsed.HasValue &&
            vramTotal.HasValue &&
            vramTotal.Value > 0)
        {
            double free = Math.Max(
                0, vramTotal.Value - vramUsed.Value);

            VramUsage.Text =
                $"{vramUsed.Value:F2} / {vramTotal.Value:F2} GB";

            VramBar.Value = Math.Clamp(
                vramUsed.Value / vramTotal.Value * 100,
                0, 100);

            VramDetails.Text =
                $"Used: {vramUsed.Value * 1024:F0} MB | " +
                $"Free: {free * 1024:F0} MB";
        }
        else
        {
            VramUsage.Text = "-- GB";
            VramBar.Value = 0;
            VramDetails.Text = "Used: -- | Free: --";
        }

        var ramUsed = ReadDouble(root, "ramUsedGb");
        var ramTotal = ReadDouble(root, "ramTotalGb");

        if (ramUsed.HasValue &&
            ramTotal.HasValue &&
            ramTotal.Value > 0)
        {
            double free = Math.Max(
                0, ramTotal.Value - ramUsed.Value);

            RamUsage.Text =
                $"{ramUsed.Value:F2} / {ramTotal.Value:F2} GB";

            RamBar.Value = Math.Clamp(
                ramUsed.Value / ramTotal.Value * 100,
                0, 100);

            RamDetails.Text =
                $"Used: {ramUsed.Value:F2} GB | " +
                $"Free: {free:F2} GB";
        }
        else
        {
            RamUsage.Text = "-- GB";
            RamBar.Value = 0;
            RamDetails.Text = "Used: -- | Free: --";
        }
    }

    private void ResetHardwareDisplay()
    {
        CpuUsage.Text = "-- %";
        GpuUsage.Text = "-- %";
        RamUsage.Text = "-- GB";
        VramUsage.Text = "-- GB";

        CpuBar.Value = 0;
        GpuBar.Value = 0;
        RamBar.Value = 0;
        VramBar.Value = 0;

        CpuDetails.Text = "Hardware data unavailable";
        GpuDetails.Text = "Hardware data unavailable";
        RamDetails.Text = "Used: -- | Free: --";
        VramDetails.Text = "Used: -- | Free: --";
    }

    private static string HardwareText(
        JsonElement root,
        string property)
    {
        return root.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "N/A"
            : "N/A";
    }

    private static string HardwareFormat(
        double? value,
        string unit,
        string format = "F1")
    {
        return value.HasValue
            ? value.Value.ToString(format) + " " + unit
            : "N/A";
    }
}
