
using Microsoft.Data.Sqlite;
using System.Globalization;

public static class MonitorEfficiency
{
    private static readonly string DatabasePath = MonitorPaths.DatabasePath;

    private const double MaxSampleGap = 15;

    private sealed record TimeRange(
        DateTimeOffset Start,
        DateTimeOffset End);

    private sealed record HardwareSample(
        DateTimeOffset Time,
        double? Power);

    public static void Register(WebApplication app)
    {
        app.MapGet("/monitor/efficiency",
            (int? hours) =>
            {
                return Results.Json(
                    Calculate(hours ?? 24));
            });
    }

    private static object Calculate(int hours)
    {
        hours = Math.Clamp(hours, 1, 2160);

        var now = DateTimeOffset.UtcNow;
        var since = now.AddHours(-hours);

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = 5
            }.ToString());

        connection.Open();

        using var transaction =
            connection.BeginTransaction(deferred: true);

        var requests = new List<TimeRange>();
        var completed = new List<TimeRange>();

        long outputTokens = 0;

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;

            command.CommandText = """
                SELECT started_at,
                       completed_at,
                       output_tokens,
                       status
                FROM requests
                WHERE completed_at >= $since
                AND started_at <= $until
                ORDER BY started_at;
                """;

            command.Parameters.AddWithValue(
                "$since", since.ToString("O"));

            command.Parameters.AddWithValue(
                "$until", now.ToString("O"));

            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                if (reader.IsDBNull(0) ||
                    reader.IsDBNull(1))
                    continue;

                if (!TryTime(reader.GetString(0),
                        out var start) ||
                    !TryTime(reader.GetString(1),
                        out var end))
                    continue;

                if (end <= start)
                    continue;

                var clippedStart =
                    start < since ? since : start;

                var clippedEnd =
                    end > now ? now : end;

                if (clippedEnd <= clippedStart)
                    continue;

                requests.Add(new TimeRange(
                    clippedStart, clippedEnd));

                bool success =
                    !reader.IsDBNull(3) &&
                    reader.GetString(3) == "Completed";

                if (success &&
                    start >= since &&
                    end <= now)
                {
                    completed.Add(
                        new TimeRange(start, end));

                    if (!reader.IsDBNull(2))
                    {
                        outputTokens += Math.Max(
                            0, reader.GetInt64(2));
                    }
                }
            }
        }

        var activeRanges = MergeRanges(requests);

        var completedRanges =
            MergeRanges(completed);

        double requestActiveSeconds =
            activeRanges.Sum(r =>
                (r.End - r.Start).TotalSeconds);

        double completedSeconds =
            completedRanges.Sum(r =>
                (r.End - r.Start).TotalSeconds);

        double monitoredSeconds = 0;
        double activeSeconds = 0;
        double powerCoverageSeconds = 0;
        double completedPowerSeconds = 0;

        double totalJoules = 0;
        double activeJoules = 0;
        double completedJoules = 0;

        long samples = 0;

        HardwareSample? previous = null;

        int activeIndex = 0;
        int completedIndex = 0;

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;

            command.CommandText = """
                SELECT timestamp, gpu_power_watts
                FROM hardware_samples
                WHERE timestamp >= $since
                AND timestamp <= $until
                ORDER BY timestamp;
                """;

            command.Parameters.AddWithValue(
                "$since",
                since.AddSeconds(-MaxSampleGap)
                    .ToString("O"));

            command.Parameters.AddWithValue(
                "$until", now.ToString("O"));

            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                if (reader.IsDBNull(0) ||
                    !TryTime(reader.GetString(0),
                        out var time))
                    continue;

                double? power = reader.IsDBNull(1)
                    ? null
                    : reader.GetDouble(1);

                if (power.HasValue &&
                    (!double.IsFinite(power.Value) ||
                     power.Value < 0))
                {
                    power = null;
                }

                var current =
                    new HardwareSample(time, power);

                if (time >= since)
                    samples++;

                if (previous != null)
                {
                    double fullDuration =
                        (current.Time - previous.Time)
                        .TotalSeconds;

                    if (fullDuration > 0 &&
                        fullDuration <= MaxSampleGap)
                    {
                        var start = previous.Time < since
                            ? since
                            : previous.Time;

                        var end = current.Time;

                        double duration =
                            (end - start).TotalSeconds;

                        if (duration > 0)
                        {
                            monitoredSeconds += duration;

                            bool hasPower =
                                previous.Power.HasValue &&
                                current.Power.HasValue;

                            double p1 =
                                previous.Power ?? 0;

                            double p2 =
                                current.Power ?? 0;

                            double Energy(
                                DateTimeOffset a,
                                DateTimeOffset b)
                            {
                                if (!hasPower)
                                    return 0;

                                double x1 =
                                    (a - previous.Time)
                                    .TotalSeconds /
                                    fullDuration;

                                double x2 =
                                    (b - previous.Time)
                                    .TotalSeconds /
                                    fullDuration;

                                double wa =
                                    p1 + (p2 - p1) * x1;

                                double wb =
                                    p1 + (p2 - p1) * x2;

                                return (wa + wb) / 2 *
                                    (b - a).TotalSeconds;
                            }

                            var active = Overlap(
                                activeRanges,
                                ref activeIndex,
                                start, end, Energy);

                            activeSeconds +=
                                active.Seconds;

                            if (hasPower)
                            {
                                powerCoverageSeconds +=
                                    duration;

                                totalJoules +=
                                    Energy(start, end);

                                activeJoules +=
                                    active.Joules;

                                var success = Overlap(
                                    completedRanges,
                                    ref completedIndex,
                                    start, end, Energy);

                                completedPowerSeconds +=
                                    success.Seconds;

                                completedJoules +=
                                    success.Joules;
                            }
                        }
                    }
                }

                previous = current;
            }
        }

        transaction.Commit();

        double idleSeconds = Math.Max(
            0, monitoredSeconds - activeSeconds);

        double periodSeconds =
            (now - since).TotalSeconds;

        double? activityPercent =
            monitoredSeconds > 0
                ? activeSeconds /
                  monitoredSeconds * 100
                : null;

        double? powerCoveragePercent =
            monitoredSeconds > 0
                ? powerCoverageSeconds /
                  monitoredSeconds * 100
                : null;

        double? efficiencyCoveragePercent =
            completedSeconds > 0
                ? Math.Min(100,
                    completedPowerSeconds /
                    completedSeconds * 100)
                : null;

        double? tokensPerJoule =
            completedJoules > 0 &&
            efficiencyCoveragePercent >= 99.99
                ? outputTokens / completedJoules
                : null;

        return new
        {
            period_hours = hours,

            hardware_samples = samples,

            monitored_seconds =
                Math.Round(monitoredSeconds, 2),

            unmonitored_seconds = Math.Round(
                Math.Max(0,
                    periodSeconds - monitoredSeconds), 2),

            request_active_seconds =
                Math.Round(requestActiveSeconds, 2),

            active_seconds =
                Math.Round(activeSeconds, 2),

            idle_seconds =
                Math.Round(idleSeconds, 2),

            activity_percent =
                Round(activityPercent, 4),

            power_coverage_percent =
                Round(powerCoveragePercent, 2),

            gpu_energy_kwh = powerCoverageSeconds > 0
                ? (double?)Math.Round(
                    totalJoules / 3600000, 6)
                : null,

            active_gpu_energy_kwh =
                powerCoverageSeconds > 0
                    ? (double?)Math.Round(
                        activeJoules / 3600000, 6)
                    : null,

            idle_gpu_energy_kwh =
                powerCoverageSeconds > 0
                    ? (double?)Math.Round(
                        Math.Max(0,
                            totalJoules - activeJoules)
                        / 3600000, 6)
                    : null,

            completed_output_tokens = outputTokens,

            efficiency_coverage_percent =
                Round(efficiencyCoveragePercent, 2),

            tokens_per_joule =
                Round(tokensPerJoule, 6),

            tokens_per_wh =
                Round(tokensPerJoule * 3600, 2)
        };
    }

    private static bool TryTime(
        string value,
        out DateTimeOffset time)
    {
        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out time);
    }

    private static double? Round(
        double? value, int digits)
    {
        return value.HasValue
            ? Math.Round(value.Value, digits)
            : null;
    }

    private static List<TimeRange> MergeRanges(
        List<TimeRange> ranges)
    {
        var merged = new List<TimeRange>();

        foreach (var range in ranges
            .OrderBy(r => r.Start))
        {
            if (merged.Count == 0)
            {
                merged.Add(range);
                continue;
            }

            var last = merged[^1];

            if (range.Start <= last.End)
            {
                merged[^1] = new TimeRange(
                    last.Start,
                    range.End > last.End
                        ? range.End
                        : last.End);
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }

    private static (double Seconds, double Joules)
        Overlap(
            List<TimeRange> ranges,
            ref int index,
            DateTimeOffset start,
            DateTimeOffset end,
            Func<DateTimeOffset,
                 DateTimeOffset, double> energy)
    {
        while (index < ranges.Count &&
               ranges[index].End <= start)
        {
            index++;
        }

        double seconds = 0;
        double joules = 0;

        for (int i = index;
             i < ranges.Count;
             i++)
        {
            var range = ranges[i];

            if (range.Start >= end)
                break;

            var a = range.Start > start
                ? range.Start : start;

            var b = range.End < end
                ? range.End : end;

            if (b <= a)
                continue;

            seconds += (b - a).TotalSeconds;
            joules += energy(a, b);
        }

        return (seconds, joules);
    }
}

