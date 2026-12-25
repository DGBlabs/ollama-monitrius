
using LibreHardwareMonitor.Hardware;
using Microsoft.Data.Sqlite;
using System.Diagnostics;

public sealed class HardwareLogger : BackgroundService
{
    private static readonly string DatabasePath = MonitorPaths.DatabasePath;

    private readonly ILogger<HardwareLogger> _logger;

    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMemoryEnabled = true
    };

    private HardwareSnapshot? _latest;

    private long _lastClientRequest;

    public HardwareLogger(
        ILogger<HardwareLogger> logger)
    {
        _logger = logger;
    }

    public HardwareSnapshot? GetCurrent()
    {
        Interlocked.Exchange(
            ref _lastClientRequest,
            Stopwatch.GetTimestamp());

        return Volatile.Read(ref _latest);
    }

    private bool HasActiveClient()
    {
        long last = Interlocked.Read(
            ref _lastClientRequest);

        return last != 0 &&
            Stopwatch.GetElapsedTime(last)
                < TimeSpan.FromSeconds(5);
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        try
        {
            _computer.Open();

            _logger.LogInformation(
                "Unified hardware collector started. " +
                "Active: 1 second. Background: 5 seconds.");

            // Schedule against monotonic deadlines, not completion times.
            long second = Stopwatch.Frequency;
            long saveInterval = 5 * second;
            long nextSave = Stopwatch.GetTimestamp();
            long lastSample = nextSave - saveInterval;

            while (!stoppingToken.IsCancellationRequested)
            {
                long now = Stopwatch.GetTimestamp();
                long sampleInterval = HasActiveClient()
                    ? second : saveInterval;

                bool saveDue = now >= nextSave;
                bool sampleDue = now - lastSample >= sampleInterval;

                if (sampleDue || saveDue)
                {
                    lastSample = now;

                    // Skip missed deadlines rather than writing catch-up samples.
                    if (saveDue)
                        nextSave += ((now - nextSave) / saveInterval + 1)
                            * saveInterval;

                    try
                    {
                        var snapshot = CollectSnapshot();
                        Volatile.Write(ref _latest, snapshot);

                        if (saveDue)
                            SaveSample(snapshot);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(
                            ex, "Hardware sample failed");
                    }
                }

                now = Stopwatch.GetTimestamp();
                sampleInterval = HasActiveClient()
                    ? second : saveInterval;
                long nextWake = Math.Min(nextSave,
                    lastSample + sampleInterval);

                // Recheck client activity at least once per second.
                long delayTicks = Math.Clamp(nextWake - now, 0L, second);
                var delay = TimeSpan.FromSeconds(
                    (double)delayTicks / second);

                if (delay < TimeSpan.FromMilliseconds(1))
                    delay = TimeSpan.FromMilliseconds(1);

                await Task.Delay(delay, stoppingToken);
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex, "Hardware collector failed");
        }
        finally
        {
            _computer.Close();

            _logger.LogInformation(
                "Hardware collector stopped.");
        }
    }

    private HardwareSnapshot CollectSnapshot()
    {
        string? cpuName = null;
        string? gpuName = null;

        double? cpuLoad = null;
        double? cpuTemp = null;
        double? cpuClock = null;

        double? gpuLoad = null;
        double? gpuTemp = null;
        double? gpuPower = null;
        double? gpuClock = null;

        double? ramUsed = null;
        double? ramTotal = null;

        double? vramUsed = null;
        double? vramTotal = null;

        foreach (var hardware in _computer.Hardware)
        {
            UpdateHardware(hardware);

            switch (hardware.HardwareType)
            {
                case HardwareType.Cpu:

                    cpuName = hardware.Name;

                    cpuLoad = Read(
                        hardware, SensorType.Load,
                        "CPU Total");

                    cpuTemp = Read(
                        hardware,
                        SensorType.Temperature,
                        "Core (Tctl/Tdie)",
                        "CPU Package",
                        "Tdie");

                    if (cpuTemp <= 0)
                        cpuTemp = null;

                    foreach (var sensor in hardware.Sensors)
                    {
                        if (sensor.SensorType != SensorType.Clock ||
                            !sensor.Name.Contains(
                                "Core",
                                StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (sensor.Value is float clock &&
                            float.IsFinite(clock) &&
                            clock > 0)
                        {
                            cpuClock = Math.Max(
                                cpuClock ?? 0, clock);
                        }
                    }

                    break;

                case HardwareType.Memory:

                    ramUsed = Read(
                        hardware, SensorType.Data,
                        "Memory Used");

                    var available = Read(
                        hardware, SensorType.Data,
                        "Memory Available");

                    if (ramUsed.HasValue &&
                        available.HasValue)
                    {
                        ramTotal = ramUsed + available;
                    }

                    break;

                case HardwareType.GpuNvidia:

                    gpuName = hardware.Name;

                    gpuLoad = Read(
                        hardware, SensorType.Load,
                        "GPU Core");

                    gpuTemp = Read(
                        hardware, SensorType.Temperature,
                        "GPU Core");

                    gpuPower = Read(
                        hardware, SensorType.Power,
                        "GPU Package", "GPU Total");

                    gpuClock = Read(
                        hardware, SensorType.Clock,
                        "GPU Core");

                    vramUsed = Read(
                        hardware, SensorType.SmallData,
                        "GPU Memory Used") / 1024.0;

                    vramTotal = Read(
                        hardware, SensorType.SmallData,
                        "GPU Memory Total") / 1024.0;

                    if (!vramTotal.HasValue)
                    {
                        var free = Read(
                            hardware, SensorType.SmallData,
                            "GPU Memory Free") / 1024.0;

                        if (vramUsed.HasValue &&
                            free.HasValue)
                        {
                            vramTotal = vramUsed + free;
                        }
                    }

                    break;
            }
        }

        return new HardwareSnapshot(
            DateTimeOffset.UtcNow,
            cpuName,
            gpuName,
            cpuLoad,
            cpuTemp,
            cpuClock,
            gpuLoad,
            gpuTemp,
            gpuPower,
            gpuClock,
            ramUsed,
            ramTotal,
            vramUsed,
            vramTotal);
    }

    private static void SaveSample(
        HardwareSnapshot sample)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWrite,
                DefaultTimeout = 5
            }.ToString());

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            INSERT INTO hardware_samples (
                timestamp,
                cpu_load,
                gpu_load,
                ram_used_gb,
                ram_total_gb,
                vram_used_gb,
                vram_total_gb,
                gpu_temperature,
                gpu_power_watts,
                gpu_clock_mhz,
                cpu_temperature,
                cpu_clock_mhz
            )
            VALUES (
                $time,
                $cpu,
                $gpu,
                $ramUsed,
                $ramTotal,
                $vramUsed,
                $vramTotal,
                $gpuTemp,
                $gpuPower,
                $gpuClock,
                $cpuTemp,
                $cpuClock
            );
            """;

        command.Parameters.AddWithValue(
            "$time", sample.Timestamp.ToString("O"));

        command.Parameters.AddWithValue(
            "$cpu", Db(sample.CpuLoad));

        command.Parameters.AddWithValue(
            "$gpu", Db(sample.GpuLoad));

        command.Parameters.AddWithValue(
            "$ramUsed", Db(sample.RamUsedGb));

        command.Parameters.AddWithValue(
            "$ramTotal", Db(sample.RamTotalGb));

        command.Parameters.AddWithValue(
            "$vramUsed", Db(sample.VramUsedGb));

        command.Parameters.AddWithValue(
            "$vramTotal", Db(sample.VramTotalGb));

        command.Parameters.AddWithValue(
            "$gpuTemp", Db(sample.GpuTemperature));

        command.Parameters.AddWithValue(
            "$gpuPower", Db(sample.GpuPowerWatts));

        command.Parameters.AddWithValue(
            "$gpuClock", Db(sample.GpuClockMhz));

        command.Parameters.AddWithValue(
            "$cpuTemp", Db(sample.CpuTemperature));

        command.Parameters.AddWithValue(
            "$cpuClock", Db(sample.CpuClockMhz));

        command.ExecuteNonQuery();
    }

    private static void UpdateHardware(
        IHardware hardware)
    {
        hardware.Update();

        foreach (var subHardware in hardware.SubHardware)
        {
            UpdateHardware(subHardware);
        }
    }

    private static double? Read(
        IHardware hardware,
        SensorType type,
        params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.SensorType != type ||
                    !string.Equals(
                        sensor.Name,
                        name,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (sensor.Value is float value &&
                    float.IsFinite(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static object Db(double? value)
    {
        return value.HasValue
            ? (object)value.Value
            : DBNull.Value;
    }
}

public sealed record HardwareSnapshot(
    DateTimeOffset Timestamp,
    string? CpuName,
    string? GpuName,
    double? CpuLoad,
    double? CpuTemperature,
    double? CpuClockMhz,
    double? GpuLoad,
    double? GpuTemperature,
    double? GpuPowerWatts,
    double? GpuClockMhz,
    double? RamUsedGb,
    double? RamTotalGb,
    double? VramUsedGb,
    double? VramTotalGb);

