
using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;

public static class MonitorAnalytics
{
    private static readonly string DatabasePath = MonitorPaths.DatabasePath;

    public static void Register(WebApplication app)
    {
        app.MapGet("/monitor/charts", (int? hours) =>
            Results.Json(ReadCharts(Math.Clamp(hours ?? 24, 1, 2160))));

        app.MapGet("/monitor/history",
            (int? hours, int? limit, string? model) =>
        {
            return Results.Json(Query("""
                SELECT *
                FROM requests
                WHERE started_at >= $since
                AND ($model IS NULL OR model = $model)
                ORDER BY id DESC
                LIMIT $limit;
                """, hours, limit, model));
        });

        app.MapGet("/monitor/analytics",
            (int? hours, string? model) =>
        {
            return Results.Json(Query("""
                SELECT
                    COUNT(*) AS total_requests,

                    COUNT(CASE WHEN status = 'Completed'
                        THEN 1 END) AS completed_requests,

                    COUNT(CASE WHEN status = 'Cancelled'
                        THEN 1 END) AS cancelled_requests,

                    COUNT(CASE WHEN status NOT IN
                        ('Completed', 'Cancelled')
                        THEN 1 END) AS failed_requests,

                    COALESCE(SUM(prompt_tokens), 0)
                        AS prompt_tokens,

                    COALESCE(SUM(output_tokens), 0)
                        AS output_tokens,

                    COALESCE(SUM(total_tokens), 0)
                        AS total_tokens,

                    COALESCE(SUM(cached_tokens), 0)
                        AS cached_tokens,

                    COALESCE(SUM(elapsed_seconds), 0)
                        AS request_seconds,

                    ROUND(AVG(CASE
                        WHEN status = 'Completed'
                        AND generation_speed > 0
                        THEN generation_speed END), 2)
                        AS avg_generation_speed,

                    ROUND(MIN(CASE
                        WHEN status = 'Completed'
                        AND generation_speed > 0
                        THEN generation_speed END), 2)
                        AS min_generation_speed,

                    ROUND(MAX(CASE
                        WHEN status = 'Completed'
                        AND generation_speed > 0
                        THEN generation_speed END), 2)
                        AS max_generation_speed,

                    ROUND(AVG(CASE
                        WHEN status = 'Completed'
                        AND prompt_speed > 0
                        THEN prompt_speed END), 2)
                        AS avg_prompt_speed, ROUND(AVG(CASE WHEN status = 'Completed' AND prompt_speed > 0 AND cached_tokens = 0 THEN prompt_speed END), 2) AS avg_prompt_speed_uncached, ROUND(AVG(CASE WHEN status = 'Completed' AND prompt_speed > 0 AND cached_tokens > 0 THEN prompt_speed END), 2) AS avg_prompt_speed_cached, COUNT(CASE WHEN status = 'Completed' AND generation_speed > 0 THEN 1 END) AS generation_speed_samples, ROUND(AVG(CASE WHEN status = 'Completed' AND elapsed_seconds > 0 AND output_tokens > 0 THEN 1.0 * output_tokens / elapsed_seconds END), 2) AS avg_end_to_end_speed,

                    ROUND(100.0 *
                        COUNT(CASE WHEN status = 'Completed'
                            THEN 1 END)
                        / NULLIF(COUNT(*), 0), 2)
                        AS success_percent, COUNT(CASE WHEN status = 'Completed' AND ttft_seconds IS NOT NULL THEN 1 END) AS ttft_samples, ROUND(AVG(CASE WHEN status = 'Completed' AND ttft_seconds >= 0 THEN ttft_seconds * 1000 END), 2) AS avg_ttft_ms, ROUND(MIN(CASE WHEN status = 'Completed' AND ttft_seconds >= 0 THEN ttft_seconds * 1000 END), 2) AS min_ttft_ms, ROUND(MAX(CASE WHEN status = 'Completed' AND ttft_seconds >= 0 THEN ttft_seconds * 1000 END), 2) AS max_ttft_ms

                FROM requests
                WHERE started_at >= $since
                AND ($model IS NULL OR model = $model);
                """, hours, null, model).FirstOrDefault());
        });

        app.MapGet("/monitor/hardware",
            (int? hours, int? limit) =>
        {
            return Results.Json(Query("""
                SELECT *
                FROM (
                    SELECT *
                    FROM hardware_samples
                    WHERE timestamp >= $since
                    ORDER BY id DESC
                    LIMIT $limit
                )
                ORDER BY id ASC;
                """, hours, limit, null));
        });

        app.MapGet("/monitor/hardware/summary",
            (int? hours) =>
        {
            return Results.Json(Query("""
                SELECT
                    COUNT(*) AS samples,

                    ROUND(AVG(cpu_load), 2)
                        AS avg_cpu_load,

                    ROUND(MAX(cpu_load), 2)
                        AS max_cpu_load,

                    ROUND(AVG(gpu_load), 2)
                        AS avg_gpu_load,

                    ROUND(MAX(gpu_load), 2)
                        AS max_gpu_load,

                    ROUND(AVG(ram_used_gb), 2)
                        AS avg_ram_gb,

                    ROUND(MAX(ram_used_gb), 2)
                        AS max_ram_gb,

                    ROUND(AVG(vram_used_gb), 2)
                        AS avg_vram_gb,

                    ROUND(MAX(vram_used_gb), 2)
                        AS max_vram_gb,

                    ROUND(AVG(gpu_temperature), 2)
                        AS avg_gpu_temperature,

                    ROUND(MAX(gpu_temperature), 2)
                        AS max_gpu_temperature,

                    ROUND(AVG(gpu_power_watts), 2)
                        AS avg_gpu_power,

                    ROUND(MAX(gpu_power_watts), 2)
                        AS max_gpu_power,

                    ROUND(AVG(gpu_clock_mhz), 2)
                        AS avg_gpu_clock,

                    ROUND(MAX(gpu_clock_mhz), 2)
                        AS max_gpu_clock

                FROM hardware_samples
                WHERE timestamp >= $since;
                """, hours, null, null).FirstOrDefault());
        });

        app.MapGet("/monitor/last-measured", (string? model) => Results.Json(Query("SELECT * FROM requests WHERE status = 'Completed' AND output_tokens > 1 AND generation_speed > 0 AND ($model IS NULL OR model = $model) ORDER BY completed_at DESC, id DESC LIMIT 1", null, 1, model).FirstOrDefault()));

        app.MapGet("/monitor/models", () =>
        {
            return Results.Json(Query("""
                SELECT
                    model,
                    COUNT(*) AS requests,
                    SUM(total_tokens) AS total_tokens,
                    ROUND(AVG(CASE
                        WHEN status = 'Completed'
                        AND generation_speed > 0
                        THEN generation_speed END), 2)
                        AS avg_generation_speed
                FROM requests
                GROUP BY model
                ORDER BY requests DESC;
                """, null, null, null));
        });

        app.MapGet("/monitor/export",
            (int? hours, string? model) =>
        {
            var rows = Query("""
                SELECT *
                FROM requests
                WHERE started_at >= $since
                AND ($model IS NULL OR model = $model)
                ORDER BY id ASC;
                """, hours, null, model);

            return Results.File(
                ToCsv(rows),
                "text/csv; charset=utf-8",
                $"ollama-history-{DateTime.Now:yyyy-MM-dd}.csv");
        });
    }

    private sealed record PlotPoint(string timestamp, double? value);

    private sealed class PlotBucket
    {
        public long Index = -1;
        public PlotPoint? First, Last, Min, Max;
        public readonly List<PlotPoint> Points = new();
        public DateTimeOffset? Previous;

        public void Flush()
        {
            Points.AddRange(new[] { First, Min, Max, Last }
                .OfType<PlotPoint>().Distinct().OrderBy(p => p.timestamp, StringComparer.Ordinal));
            First = Last = Min = Max = null;
        }

        public void Add(DateTimeOffset time, double? value, long index, bool hardware)
        {
            if (Index != index) { Flush(); Index = index; }
            if (hardware && Previous.HasValue && time - Previous.Value > TimeSpan.FromSeconds(15))
            {
                Flush();
                Points.Add(new PlotPoint(Previous.Value.AddTicks(1).ToString("O"), null));
            }
            Previous = time;
            var point = new PlotPoint(time.ToString("O"), value);
            if (!value.HasValue)
            {
                Flush();
                if (Points.Count == 0 || Points[^1].value.HasValue) Points.Add(point);
                return;
            }
            First ??= point;
            Last = point;
            if (Min == null || value.Value < Min.value!.Value) Min = point;
            if (Max == null || value.Value > Max.value!.Value) Max = point;
        }
    }

    private static object ReadCharts(int hours)
    {
        var now = DateTimeOffset.UtcNow;
        var since = now.AddHours(-hours);
        var bucketSeconds = Math.Max(5, (int)Math.Ceiling(hours * 3600.0 / 600));
        var names = new[] { "cpu_load", "gpu_load", "ram_used_gb", "vram_used_gb", "gpu_temperature", "gpu_power_watts" };
        var series = names.Append("generation_speed").ToDictionary(n => n, _ => new PlotBucket());
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 5
        }.ToString());
        connection.Open();
        void Read(string sql, string[] fields, bool hardware)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$since", since.ToString("O"));
            command.Parameters.AddWithValue("$now", now.ToString("O"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!DateTimeOffset.TryParse(reader.GetString(0), out var time)) continue;
                time = time.ToUniversalTime();
                long index = Math.Max(0, (long)((time - since).TotalSeconds / bucketSeconds));
                for (int i = 0; i < fields.Length; i++)
                {
                    double? value = reader.IsDBNull(i + 1) ? null : reader.GetDouble(i + 1);
                    if (value.HasValue && (!double.IsFinite(value.Value) || value.Value < 0)) value = null;
                    series[fields[i]].Add(time, value, index, hardware);
                }
            }
        }
        Read("SELECT timestamp, " + string.Join(", ", names) + " FROM hardware_samples WHERE timestamp >= $since AND timestamp <= $now ORDER BY timestamp, id", names, true);
        Read("SELECT completed_at, generation_speed FROM requests WHERE started_at >= $since AND completed_at <= $now AND status = 'Completed' AND generation_speed > 0 ORDER BY completed_at, id", new[] { "generation_speed" }, false);
        foreach (var item in series.Values) item.Flush();
        return new { bucket_seconds = bucketSeconds, series = series.ToDictionary(x => x.Key, x => x.Value.Points) };
    }

    private static List<Dictionary<string, object?>> Query(
        string sql,
        int? hours,
        int? limit,
        string? model)
    {
        var result =
            new List<Dictionary<string, object?>>();

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = 5
            }.ToString());

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = sql;

        var period = Math.Clamp(
            hours ?? 24, 1, 2160);

        var since = DateTimeOffset.UtcNow
            .AddHours(-period)
            .ToString("O");

        command.Parameters.AddWithValue(
            "$since", since);

        command.Parameters.AddWithValue(
            "$limit", Math.Clamp(limit ?? 500, 1, 20000));

        command.Parameters.AddWithValue(
            "$model",
            string.IsNullOrWhiteSpace(model)
                ? (object)DBNull.Value
                : model);

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            var row = new Dictionary<string, object?>();

            for (int i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] =
                    reader.IsDBNull(i)
                        ? null
                        : reader.GetValue(i);
            }

            result.Add(row);
        }

        return result;
    }

    private static byte[] ToCsv(
        List<Dictionary<string, object?>> rows)
    {
        var builder = new StringBuilder();

        if (rows.Count > 0)
        {
            var columns = rows[0].Keys.ToArray();

            builder.AppendLine(
                string.Join(",", columns.Select(Escape)));

            foreach (var row in rows)
            {
                builder.AppendLine(string.Join(",",
                    columns.Select(column =>
                        Escape(Convert.ToString(
                            row[column],
                            CultureInfo.InvariantCulture)
                            ?? ""))));
            }
        }

        return Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(
                builder.ToString()))
            .ToArray();
    }

    private static string Escape(string value)
    {
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
