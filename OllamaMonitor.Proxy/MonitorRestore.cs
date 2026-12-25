
using Microsoft.Data.Sqlite;
using System.Globalization;

public static class MonitorRestore
{
    private static readonly string DatabasePath = MonitorPaths.DatabasePath;

    public static RequestStats? LoadLastCompleted()
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = 5
            }.ToString());

        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT
                status,
                model,
                endpoint,
                prompt_tokens,
                output_tokens,
                total_tokens,
                cached_tokens,
                prompt_speed,
                generation_speed,
                elapsed_seconds,
                ttft_seconds,
                started_at,
                completed_at
            FROM requests
            WHERE status = 'Completed'
                AND completed_at IS NOT NULL
                AND output_tokens > 0
            ORDER BY completed_at DESC, id DESC
            LIMIT 1;
            """;

        using var reader = command.ExecuteReader();

        if (!reader.Read())
            return null;

        var result = new RequestStats
        {
            Status = ReadString(reader, "status")
                ?? "Completed",

            Model = ReadString(reader, "model"),

            Endpoint = ReadString(reader, "endpoint"),

            PromptTokens =
                ReadLong(reader, "prompt_tokens"),

            OutputTokens =
                ReadLong(reader, "output_tokens"),

            TotalTokens =
                ReadLong(reader, "total_tokens"),

            CachedTokens =
                ReadLong(reader, "cached_tokens"),

            PromptTokensPerSecond =
                ReadDouble(reader, "prompt_speed"),

            GenerationTokensPerSecond =
                ReadDouble(reader, "generation_speed"),

            ElapsedSeconds =
                ReadDouble(reader, "elapsed_seconds") ?? 0,

            TimeToFirstTokenSeconds =
                ReadDouble(reader, "ttft_seconds"),

            StartedAt =
                ReadTimestamp(reader, "started_at"),

            CompletedAt =
                ReadTimestamp(reader, "completed_at")
        };

        if (result.TotalTokens <= 0)
        {
            result.TotalTokens =
                result.PromptTokens +
                result.OutputTokens;
        }

        return result;
    }

    private static string? ReadString(
        SqliteDataReader reader,
        string name)
    {
        int index = reader.GetOrdinal(name);

        return reader.IsDBNull(index)
            ? null
            : reader.GetString(index);
    }

    private static long ReadLong(
        SqliteDataReader reader,
        string name)
    {
        int index = reader.GetOrdinal(name);

        return reader.IsDBNull(index)
            ? 0
            : reader.GetInt64(index);
    }

    private static double? ReadDouble(
        SqliteDataReader reader,
        string name)
    {
        int index = reader.GetOrdinal(name);

        if (reader.IsDBNull(index))
            return null;

        double value = reader.GetDouble(index);

        return double.IsFinite(value) && value >= 0
            ? value
            : null;
    }

    private static DateTimeOffset? ReadTimestamp(
        SqliteDataReader reader,
        string name)
    {
        string? value = ReadString(reader, name);

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var timestamp)
                ? timestamp
                : null;
    }
}

