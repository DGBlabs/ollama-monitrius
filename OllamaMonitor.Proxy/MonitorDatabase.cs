
using Microsoft.Data.Sqlite;

public sealed class MonitorDatabase
{
    private readonly string _connectionString;
    private readonly object _sync = new();

    public MonitorDatabase()
    {
        string directory = MonitorPaths.DataDirectory;

        Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "monitor.db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 5
        }.ToString();

        Initialize();
    }

    private void Initialize()
    {
        using var connection =
            new SqliteConnection(_connectionString);

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;

            CREATE TABLE IF NOT EXISTS requests (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                started_at TEXT,
                completed_at TEXT,
                model TEXT,
                endpoint TEXT,
                status TEXT,
                prompt_tokens INTEGER,
                output_tokens INTEGER,
                total_tokens INTEGER,
                cached_tokens INTEGER,
                prompt_speed REAL,
                generation_speed REAL,
                elapsed_seconds REAL,
                ttft_seconds REAL
            );

            CREATE INDEX IF NOT EXISTS idx_requests_started
            ON requests(started_at);

            CREATE TABLE IF NOT EXISTS hardware_samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp TEXT NOT NULL,
                cpu_load REAL,
                gpu_load REAL,
                ram_used_gb REAL,
                ram_total_gb REAL,
                vram_used_gb REAL,
                vram_total_gb REAL,
                gpu_temperature REAL,
                gpu_power_watts REAL,
                gpu_clock_mhz REAL,
                cpu_temperature REAL,
                cpu_clock_mhz REAL
            );

            CREATE INDEX IF NOT EXISTS idx_hardware_timestamp
            ON hardware_samples(timestamp);
            """;

        command.ExecuteNonQuery();

        EnsureColumn(
            connection,
            "requests",
            "ttft_seconds",
            "REAL");
    }

    private static void EnsureColumn(
        SqliteConnection connection,
        string table,
        string column,
        string type)
    {
        bool exists = false;

        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                $"PRAGMA table_info({table});";

            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                if (string.Equals(
                    reader.GetString(1),
                    column,
                    StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (exists)
            return;

        using var migration =
            connection.CreateCommand();

        migration.CommandText =
            $"ALTER TABLE {table} " +
            $"ADD COLUMN {column} {type};";

        migration.ExecuteNonQuery();
    }

    public void SaveRequest(RequestStats stats)
    {
        lock (_sync)
        {
            using var connection =
                new SqliteConnection(_connectionString);

            connection.Open();

            using var command = connection.CreateCommand();

            command.CommandText = """
                INSERT INTO requests (
                    started_at,
                    completed_at,
                    model,
                    endpoint,
                    status,
                    prompt_tokens,
                    output_tokens,
                    total_tokens,
                    cached_tokens,
                    prompt_speed,
                    generation_speed,
                    elapsed_seconds,
                    ttft_seconds
                )
                VALUES (
                    $started,
                    $completed,
                    $model,
                    $endpoint,
                    $status,
                    $prompt,
                    $output,
                    $total,
                    $cached,
                    $promptSpeed,
                    $generationSpeed,
                    $elapsed,
                    $ttft
                );
                """;

            command.Parameters.AddWithValue(
                "$started",
                Db(stats.StartedAt?
                    .ToUniversalTime().ToString("O")));

            command.Parameters.AddWithValue(
                "$completed",
                Db(stats.CompletedAt?
                    .ToUniversalTime().ToString("O")));

            command.Parameters.AddWithValue(
                "$model", Db(stats.Model));

            command.Parameters.AddWithValue(
                "$endpoint", Db(stats.Endpoint));

            command.Parameters.AddWithValue(
                "$status", stats.Status);

            command.Parameters.AddWithValue(
                "$prompt", stats.PromptTokens);

            command.Parameters.AddWithValue(
                "$output", stats.OutputTokens);

            command.Parameters.AddWithValue(
                "$total",
                stats.TotalTokens > 0
                    ? stats.TotalTokens
                    : stats.PromptTokens + stats.OutputTokens);

            command.Parameters.AddWithValue(
                "$cached", stats.CachedTokens);

            command.Parameters.AddWithValue(
                "$promptSpeed",
                Db(stats.PromptTokensPerSecond));

            command.Parameters.AddWithValue(
                "$generationSpeed",
                Db(stats.GenerationTokensPerSecond));

            command.Parameters.AddWithValue(
                "$elapsed", stats.ElapsedSeconds);

            double? ttft = stats.TimeToFirstTokenSeconds;

            if (ttft.HasValue &&
                (!double.IsFinite(ttft.Value) ||
                 ttft.Value < 0))
            {
                ttft = null;
            }

            command.Parameters.AddWithValue(
                "$ttft", Db(ttft));

            command.ExecuteNonQuery();
        }
    }

    private static object Db(object? value)
    {
        return value ?? DBNull.Value;
    }
}

