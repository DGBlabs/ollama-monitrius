
using Microsoft.Data.Sqlite;

public sealed class RetentionSettings
{
    private static readonly string DatabasePath = MonitorPaths.DatabasePath;

    private readonly object _sync = new();

    private bool _enabled;

    public RetentionSettings()
    {
        using var connection = OpenConnection();

        using var command = connection.CreateCommand();

        command.CommandText = """
            CREATE TABLE IF NOT EXISTS monitor_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            INSERT OR IGNORE INTO monitor_settings
                (key, value)
            VALUES ('retention_enabled', '1');
            """;

        command.ExecuteNonQuery();

        command.CommandText = """
            SELECT value
            FROM monitor_settings
            WHERE key = 'retention_enabled';
            """;

        _enabled =
            Convert.ToString(command.ExecuteScalar()) == "1";
    }

    public bool Enabled
    {
        get
        {
            lock (_sync)
                return _enabled;
        }
    }

    public void SetEnabled(bool enabled)
    {
        lock (_sync)
        {
            if (_enabled == enabled)
                return;

            using var connection = OpenConnection();

            using var command = connection.CreateCommand();

            command.CommandText = """
                INSERT INTO monitor_settings (key, value)
                VALUES ('retention_enabled', $value)
                ON CONFLICT(key)
                DO UPDATE SET value = excluded.value;
                """;

            command.Parameters.AddWithValue(
                "$value", enabled ? "1" : "0");

            command.ExecuteNonQuery();

            _enabled = enabled;
        }
    }

    public int ExecuteIfEnabled(Func<int> operation)
    {
        lock (_sync)
        {
            if (!_enabled)
                return 0;

            return operation();
        }
    }

    public void Register(WebApplication app)
    {
        app.MapGet("/monitor/retention", () =>
            Results.Json(new
            {
                enabled = Enabled,
                retention_days = 90
            }));

        app.MapPost("/monitor/retention",
            (RetentionUpdate update) =>
        {
            if (update.Enabled is not bool enabled)
            {
                return Results.BadRequest(new
                {
                    error = "enabled is required"
                });
            }

            if (enabled &&
                !Enabled &&
                !update.Confirmed)
            {
                return Results.BadRequest(new
                {
                    error = "Confirmation required"
                });
            }

            SetEnabled(enabled);

            return Results.Ok(new
            {
                enabled = Enabled,
                retention_days = 90
            });
        });
    }

    private static SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                DefaultTimeout = 5
            }.ToString());

        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public sealed record RetentionUpdate(
        bool? Enabled,
        bool Confirmed = false);
}

