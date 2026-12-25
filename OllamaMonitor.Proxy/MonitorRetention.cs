
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Globalization;

public sealed class MonitorRetention : BackgroundService
{
    private static readonly string DatabasePath = MonitorPaths.DatabasePath;

    private const int RetentionDays = 90;
    private const int BatchSize = 5000;

    private readonly ILogger<MonitorRetention> _logger;
    private readonly RetentionSettings _settings;

    public MonitorRetention(
        ILogger<MonitorRetention> logger,
        RetentionSettings settings)
    {
        _logger = logger;
        _settings = settings;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(
                TimeSpan.FromSeconds(15),
                stoppingToken);

            using var timer = new PeriodicTimer(
                TimeSpan.FromHours(24));

            do
            {
                try
                {
                    if (_settings.Enabled)
                    {
                        await CleanupAsync(stoppingToken);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "Automatic history cleanup is disabled.");
                    }
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Database retention cleanup failed");
                }
            }
            while (await timer.WaitForNextTickAsync(
                stoppingToken));
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task CleanupAsync(
        CancellationToken cancellationToken)
    {
        string cutoff = DateTimeOffset.UtcNow
            .AddDays(-RetentionDays)
            .ToString("O", CultureInfo.InvariantCulture);

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWrite,
                DefaultTimeout = 5
            }.ToString());

        connection.Open();

        long requestsDeleted = await DeleteBatchesAsync(
            connection,
            "requests",
            "started_at",
            cutoff,
            cancellationToken);

        long hardwareDeleted = await DeleteBatchesAsync(
            connection,
            "hardware_samples",
            "timestamp",
            cutoff,
            cancellationToken);

        _logger.LogInformation(
            "Retention cleanup {Status}. " +
            "Requests deleted: {Requests}. " +
            "Hardware samples deleted: {Hardware}. " +
            "Retention: {Days} days.",
            _settings.Enabled ? "completed" : "stopped",
            requestsDeleted,
            hardwareDeleted,
            RetentionDays);
    }

    private async Task<long> DeleteBatchesAsync(
        SqliteConnection connection,
        string table,
        string timestampColumn,
        string cutoff,
        CancellationToken cancellationToken)
    {
        long totalDeleted = 0;

        while (_settings.Enabled)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var command = connection.CreateCommand();

            command.CommandText = $"""
                DELETE FROM {table}
                WHERE id IN (
                    SELECT id
                    FROM {table}
                    WHERE {timestampColumn} < $cutoff
                    ORDER BY {timestampColumn}
                    LIMIT $batchSize
                );
                """;

            command.Parameters.AddWithValue(
                "$cutoff", cutoff);

            command.Parameters.AddWithValue(
                "$batchSize", BatchSize);

            int deleted = _settings.ExecuteIfEnabled(
                () => command.ExecuteNonQuery());

            totalDeleted += deleted;

            if (deleted < BatchSize)
                break;

            await Task.Delay(
                100, cancellationToken);
        }

        return totalDeleted;
    }
}

