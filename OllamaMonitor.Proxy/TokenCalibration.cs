
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;

public sealed class TokenCalibration
{
    private static readonly string DatabasePath = MonitorPaths.DatabasePath;

    private const int MaxSamples = 20;
    private const int MinTokens = 128;

    private readonly object _sync = new();

    private readonly Dictionary<
        (string Model, string Endpoint),
        CalibrationResult> _cache = new();

    public sealed record CalibrationResult(
        double Factor,
        int Samples,
        long TotalTokens,
        long TotalChunks);

    public TokenCalibration()
    {
        Initialize();
        LoadCache();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                DefaultTimeout = 5
            }.ToString());

        connection.Open();

        return connection;
    }

    private void Initialize()
    {
        using var connection = OpenConnection();

        using var command =
            connection.CreateCommand();

        command.CommandText = """
            CREATE TABLE IF NOT EXISTS token_calibration (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp TEXT NOT NULL,
                model TEXT NOT NULL,
                endpoint TEXT NOT NULL,
                output_tokens INTEGER NOT NULL,
                received_chunks INTEGER NOT NULL,
                factor REAL NOT NULL
            );

            CREATE INDEX IF NOT EXISTS
                idx_calibration_model_endpoint
            ON token_calibration(model, endpoint, id);
            """;

        command.ExecuteNonQuery();
    }

    private void LoadCache()
    {
        lock (_sync)
        {
            using var connection = OpenConnection();

            using var command =
                connection.CreateCommand();

            command.CommandText = """
                SELECT
                    model,
                    endpoint,
                    COUNT(*),
                    SUM(output_tokens),
                    SUM(received_chunks)
                FROM token_calibration
                GROUP BY model, endpoint;
                """;

            using var reader =
                command.ExecuteReader();

            _cache.Clear();

            while (reader.Read())
            {
                string model =
                    reader.GetString(0);

                string endpoint =
                    reader.GetString(1);

                int samples =
                    reader.GetInt32(2);

                long tokens =
                    reader.GetInt64(3);

                long chunks =
                    reader.GetInt64(4);

                if (chunks <= 0)
                    continue;

                _cache[(model, endpoint)] =
                    new CalibrationResult(
                        (double)tokens / chunks,
                        samples,
                        tokens,
                        chunks);
            }
        }
    }

    public CalibrationResult? Get(
        string? model,
        string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(model) ||
            string.IsNullOrWhiteSpace(endpoint))
        {
            return null;
        }

        lock (_sync)
        {
            return _cache.TryGetValue(
                (model, endpoint), out var result)
                    ? result
                    : null;
        }
    }

    public bool AddSample(
        string? model,
        string? endpoint,
        long outputTokens,
        long receivedChunks)
    {
        if (string.IsNullOrWhiteSpace(model) ||
            string.IsNullOrWhiteSpace(endpoint) ||
            outputTokens < MinTokens ||
            receivedChunks < 2)
        {
            return false;
        }

        double factor =
            (double)outputTokens / receivedChunks;

        if (!double.IsFinite(factor) ||
            factor < 0.5 ||
            factor > 8.0)
        {
            return false;
        }

        lock (_sync)
        {
            using var connection =
                OpenConnection();

            using var transaction =
                connection.BeginTransaction();

            using (var command =
                connection.CreateCommand())
            {
                command.Transaction =
                    transaction;

                command.CommandText = """
                    INSERT INTO token_calibration (
                        timestamp,
                        model,
                        endpoint,
                        output_tokens,
                        received_chunks,
                        factor
                    )
                    VALUES (
                        $timestamp,
                        $model,
                        $endpoint,
                        $tokens,
                        $chunks,
                        $factor
                    );
                    """;

                command.Parameters.AddWithValue(
                    "$timestamp",
                    DateTimeOffset.UtcNow.ToString("O"));

                command.Parameters.AddWithValue(
                    "$model", model);

                command.Parameters.AddWithValue(
                    "$endpoint", endpoint);

                command.Parameters.AddWithValue(
                    "$tokens", outputTokens);

                command.Parameters.AddWithValue(
                    "$chunks", receivedChunks);

                command.Parameters.AddWithValue(
                    "$factor", factor);

                command.ExecuteNonQuery();
            }

            using (var command =
                connection.CreateCommand())
            {
                command.Transaction =
                    transaction;

                command.CommandText = """
                    DELETE FROM token_calibration
                    WHERE model = $model
                    AND endpoint = $endpoint
                    AND id NOT IN (
                        SELECT id
                        FROM token_calibration
                        WHERE model = $model
                        AND endpoint = $endpoint
                        ORDER BY id DESC
                        LIMIT $limit
                    );
                    """;

                command.Parameters.AddWithValue(
                    "$model", model);

                command.Parameters.AddWithValue(
                    "$endpoint", endpoint);

                command.Parameters.AddWithValue(
                    "$limit", MaxSamples);

                command.ExecuteNonQuery();
            }

            CalibrationResult? result = null;

            using (var command =
                connection.CreateCommand())
            {
                command.Transaction =
                    transaction;

                command.CommandText = """
                    SELECT
                        COUNT(*),
                        SUM(output_tokens),
                        SUM(received_chunks)
                    FROM token_calibration
                    WHERE model = $model
                    AND endpoint = $endpoint;
                    """;

                command.Parameters.AddWithValue(
                    "$model", model);

                command.Parameters.AddWithValue(
                    "$endpoint", endpoint);

                using var reader =
                    command.ExecuteReader();

                if (reader.Read())
                {
                    int samples =
                        reader.GetInt32(0);

                    long tokens =
                        reader.GetInt64(1);

                    long chunks =
                        reader.GetInt64(2);

                    if (chunks > 0)
                    {
                        result = new CalibrationResult(
                            (double)tokens / chunks,
                            samples,
                            tokens,
                            chunks);
                    }
                }
            }

            transaction.Commit();

            if (result != null)
            {
                _cache[(model, endpoint)] =
                    result;
            }

            return true;
        }
    }

    public object GetAll()
    {
        lock (_sync)
        {
            var result = new List<object>();

            foreach (var item in _cache)
            {
                result.Add(new
                {
                    model = item.Key.Model,

                    endpoint = item.Key.Endpoint,

                    factor = item.Value.Factor,

                    samples = item.Value.Samples,

                    total_tokens =
                        item.Value.TotalTokens,

                    total_chunks =
                        item.Value.TotalChunks,

                    calibration_status =
                        item.Value.Samples < 5
                            ? "Learning"
                            : item.Value.Samples < 20
                                ? "Calibrating"
                                : "Ready"
                });
            }

            return result;
        }
    }
}

