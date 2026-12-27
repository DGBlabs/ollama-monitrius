using System.Diagnostics;
using System.Net;
using System.IO.Compression;
using System.Text.Json;

await using var standalone = ProxyHost.Create(args);
await standalone.RunAsync();

public static class ProxyHost
{
    public static WebApplication Create(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory, ApplicationName = typeof(ProxyHost).Assembly.GetName().Name });

        var connectionSettings = ConnectionSettings.Load(); builder.WebHost.UseUrls(connectionSettings.ProxyUrl);
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole();

        builder.Services.AddSingleton<HardwareLogger>(); builder.Services.AddHostedService<HardwareLogger>(sp => sp.GetRequiredService<HardwareLogger>()); builder.Services.AddSingleton<RetentionSettings>(); builder.Services.AddHostedService<MonitorRetention>();

        var app = builder.Build();

        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            BaseAddress = new Uri(connectionSettings.OllamaUrl),
            Timeout = Timeout.InfiniteTimeSpan
        };

        app.Lifetime.ApplicationStopped.Register(client.Dispose);

        var statsLock = new object();
        var stats = new RequestStats();
        var database = new MonitorDatabase(); try { stats = MonitorRestore.LoadLastCompleted() ?? new RequestStats(); app.Logger.LogInformation("Restored request statistics: {Model}, {Tokens} output tokens, {CompletedAt}", stats.Model, stats.OutputTokens, stats.CompletedAt); } catch (Exception ex) { app.Logger.LogWarning(ex, "Unable to restore request statistics"); } var live = new LiveInference(); live.Register(app);

        app.MapGet("/monitor/stats", () =>
        {
            lock (statsLock)
                return Results.Json(stats with { });
        });

        var shutdownGate = new ProxyShutdownGate(); app.MapGet("/monitor/health", () =>
            Results.Json(new
            {
                status = shutdownGate.GetState().Draining ? "draining" : "online", active_forwarded_requests = shutdownGate.GetState().Active,
                upstream = new Uri(connectionSettings.OllamaUrl).Authority,
                product = "OllamaMonitrius.Proxy", process_id = Environment.ProcessId, started_at = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime(), version = typeof(ProxyHost).Assembly.GetName().Version?.ToString(3) ?? "unknown"
            }));

        app.MapFallback("/{**path}", async context =>
        {
            if (!shutdownGate.TryEnter()) { context.Response.StatusCode = 503; context.Response.Headers["Retry-After"] = "5"; await context.Response.WriteAsync("Proxy is shutting down"); return; } try { var cancellation = context.RequestAborted;

            var path = context.Request.Path.ToString()
                + context.Request.QueryString;

            bool isGeneration = false;
            var metrics = new ProxyMetricsCollector();

            var timer = Stopwatch.StartNew();

            var current = new RequestStats
            {
                Status = "Processing",
                Endpoint = context.Request.Path.ToString(),
                StartedAt = DateTimeOffset.Now
            };

            try
            {
                var prepared = await ProxyTransport.PrepareAsync(
                    context.Request, cancellation);
                isGeneration = prepared.Info.IsGeneration;
                current.Model = prepared.Info.Model;
                app.Logger.LogInformation("API: {Endpoint}, Model: {Model}, Stream: {Stream}, IncludeUsage: {Usage}, InjectedUsage: {Injected}", current.Endpoint, current.Model, prepared.Info.Streaming, prepared.Info.IncludeUsage, prepared.HideInjectedUsage);

                if (isGeneration)
                {
                    lock (statsLock)
                        stats = current;
                    live.Start(current);
                }

                using var request = new HttpRequestMessage(
                    new HttpMethod(context.Request.Method),
                    new Uri(connectionSettings.OllamaUrl + path))
                {
                    Content = prepared.Content
                };

                foreach (var header in context.Request.Headers)
                {
                    if (SkipHeader(header.Key) ||
                        header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                        IsConnectionHeader(context.Request.Headers["Connection"], header.Key) ||
                        (isGeneration && header.Key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    if (!request.Headers.TryAddWithoutValidation(
                        header.Key, header.Value.ToArray()))
                    {
                        request.Content?.Headers.TryAddWithoutValidation(
                            header.Key, header.Value.ToArray());
                    }
                }

                if (request.Content is StreamContent && context.Request.ContentLength is long length)
                    request.Content.Headers.ContentLength = length;

                // Request identity encoding for inference inspection.
                if (isGeneration)
                    request.Headers.AcceptEncoding.ParseAdd("identity");

                using var response = await client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellation);

                string mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                app.Logger.LogInformation("Response: {MediaType}, HTTP: {Status}", mediaType, (int)response.StatusCode);
                bool filter = prepared.HideInjectedUsage &&
                    mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase);
                var encodings = response.Content.Headers.ContentEncoding
                    .Where(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                await using var upstream = await response.Content.ReadAsStreamAsync(cancellation);
                Stream decoded = upstream;
                try
                {
                    // Ollama normally respects identity. If it returns a compressed
                    // SSE response anyway, decode it before removing injected usage.
                    if (filter)
                    {
                        foreach (var encoding in encodings.Reverse())
                        {
                            decoded = encoding.ToLowerInvariant() switch
                            {
                                "gzip" => new GZipStream(decoded, CompressionMode.Decompress),
                                "deflate" => new ZLibStream(decoded, CompressionMode.Decompress),
                                "br" => new BrotliStream(decoded, CompressionMode.Decompress),
                                _ => throw new InvalidDataException("Unsupported SSE content encoding")
                            };
                        }
                    }

                    context.Response.StatusCode = (int)response.StatusCode;
                    foreach (var header in response.Headers.Concat(response.Content.Headers))
                    {
                        if (SkipHeader(header.Key) ||
                            IsConnectionHeader(response.Headers.TryGetValues("Connection", out var connections)
                                ? connections : Array.Empty<string>(), header.Key))
                            continue;

                        if (filter && (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("Content-MD5", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("Digest", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("Content-Digest", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("ETag", StringComparison.OrdinalIgnoreCase)))
                            continue;

                        context.Response.Headers[header.Key] = header.Value.ToArray();
                    }

                    bool inspect = isGeneration && response.IsSuccessStatusCode &&
                        (mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                         mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase)) &&
                        (encodings.Length == 0 || filter);

                    await ProxyTransport.CopyAsync(decoded, context.Response.Body,
                        mediaType, inspect, filter,
                        (root, streaming) => ObserveMetrics(root, streaming),
                        cancellation);
                }
                finally
                {
                    if (!ReferenceEquals(decoded, upstream))
                        await decoded.DisposeAsync();
                }

                void ObserveMetrics(JsonElement root, bool streaming)
                {
                    if (streaming) live.Observe(current, root);
                    lock (statsLock)
                    {
                        metrics.Observe(root);
                        current.Model = metrics.Model ?? current.Model;
                        current.PromptTokens = metrics.PromptTokens.Value ?? 0;
                        current.OutputTokens = metrics.OutputTokens.Value ?? 0;
                        current.TotalTokens = metrics.TotalTokens.Value ?? 0;
                        current.CachedTokens = metrics.CachedTokens.Value ?? 0;
                        current.PromptTokensPerSecond = metrics.PromptSpeed.Value;
                        current.GenerationTokensPerSecond = metrics.GenerationSpeed.Value;
                        current.ElapsedSeconds = timer.Elapsed.TotalSeconds;
                    }
                }

                lock (statsLock)
                {
                    current.Status = response.IsSuccessStatusCode
                        ? "Completed"
                        : $"HTTP {(int)response.StatusCode}";

                    current.ElapsedSeconds =
                        timer.Elapsed.TotalSeconds;

                    current.CompletedAt = DateTimeOffset.Now;
                }
            }
            catch (OperationCanceledException)
            {
                lock (statsLock)
                {
                    current.Status = "Cancelled";
                    current.ElapsedSeconds =
                        timer.Elapsed.TotalSeconds;

                    current.CompletedAt = DateTimeOffset.Now;
                }
            }
            catch (Exception ex)
            {
                app.Logger.LogWarning(ex, "Proxy request failed: {Endpoint}", current.Endpoint);
                lock (statsLock)
                {
                    current.Status = "Upstream error";
                    current.ElapsedSeconds =
                        timer.Elapsed.TotalSeconds;

                    current.CompletedAt = DateTimeOffset.Now;
                }

                if (!context.Response.HasStarted)
                {
                    context.Response.Clear();
                    context.Response.StatusCode = 502;

                    await context.Response.WriteAsync(
                        "Ollama upstream unavailable");
                }
                else
                {
                    context.Abort();
                }
            }
            finally
            {
                if (isGeneration)
                {
                    RequestStats snapshot;
                    lock (statsLock)
                    {
                        live.Finish(current);
                        snapshot = current with { };
                    }
                    try { database.SaveRequest(snapshot); }
                    catch (Exception ex) { app.Logger.LogError(ex, "Database write failed"); }
                }
            }
        } finally { shutdownGate.Exit(); } });

        MonitorAnalytics.Register(app); MonitorEfficiency.Register(app); app.Services.GetRequiredService<RetentionSettings>().Register(app);

          app.MapGet("/monitor/hardware/current", (HardwareLogger hardware) => Results.Json(hardware.GetCurrent()));
        app.Lifetime.ApplicationStarted.Register(() => { _ = ProxyControlChannel.RunAsync(shutdownGate, app.Lifetime, app.Logger); }); return app;

        static bool IsConnectionHeader(IEnumerable<string> values, string name)
            => values.SelectMany(value => value.Split(','))
                .Any(value => value.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));

        static bool SkipHeader(string name)
        {
            return name.Equals(
                       "Host", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Connection", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Keep-Alive", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Upgrade", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "TE", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Trailer", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Proxy-Connection", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Proxy-Authenticate", StringComparison.OrdinalIgnoreCase)
                || name.Equals(
                       "Proxy-Authorization", StringComparison.OrdinalIgnoreCase);
        }

    }
}

public sealed record RequestStats
{
    public string Status { get; set; } = "Idle";

    public string? Model { get; set; }

    public string? Endpoint { get; set; }

    public long PromptTokens { get; set; }

    public long OutputTokens { get; set; }

    public long TotalTokens { get; set; }

    public long CachedTokens { get; set; }

    public double? PromptTokensPerSecond { get; set; }

    public double? GenerationTokensPerSecond { get; set; }

    public double ElapsedSeconds { get; set; } public double? TimeToFirstTokenSeconds { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}
