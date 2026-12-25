
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

await using var standalone = ProxyHost.Create(args);
await standalone.RunAsync();

public static class ProxyHost
{
    public static WebApplication Create(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory, ApplicationName = typeof(ProxyHost).Assembly.GetName().Name });

        builder.WebHost.UseUrls("http://127.0.0.1:11435");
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
            BaseAddress = new Uri("http://127.0.0.1:11434"),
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

        app.MapGet("/monitor/health", () =>
            Results.Json(new
            {
                status = "online",
                upstream = "127.0.0.1:11434",
                version = "0.2.1"
            }));

        app.MapFallback("/{**path}", async context =>
        {
            var cancellation = context.RequestAborted;

            var path = context.Request.Path.ToString()
                + context.Request.QueryString;

            var isGeneration =
                context.Request.Path == "/api/chat" ||
                context.Request.Path == "/api/generate" ||
                context.Request.Path == "/v1/chat/completions" ||
                context.Request.Path == "/v1/completions";

            var timer = Stopwatch.StartNew();

            var current = new RequestStats
            {
                Status = "Processing",
                Endpoint = context.Request.Path.ToString(),
                StartedAt = DateTimeOffset.Now
            };

            if (isGeneration)
            {
                lock (statsLock)
                    stats = current; live.Start(current);
            }

            try
            {
                using var request = new HttpRequestMessage(
                    new HttpMethod(context.Request.Method),
                    new Uri("http://127.0.0.1:11434" + path));

                if (context.Request.ContentLength > 0 ||
                    context.Request.Headers.ContainsKey("Transfer-Encoding") ||
                    context.Request.Method == "POST" ||
                    context.Request.Method == "PUT" ||
                    context.Request.Method == "PATCH")
                {
                    request.Content = new StreamContent(
                        context.Request.Body);
                }

                foreach (var header in context.Request.Headers)
                {
                    if (SkipHeader(header.Key))
                        continue;

                    if (!request.Headers.TryAddWithoutValidation(
                        header.Key, header.Value.ToArray()))
                    {
                        request.Content?.Headers.TryAddWithoutValidation(
                            header.Key, header.Value.ToArray());
                    }
                }

                using var response = await client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellation);

                context.Response.StatusCode = (int)response.StatusCode;

                foreach (var header in response.Headers)
                {
                    if (!SkipHeader(header.Key))
                        context.Response.Headers[header.Key] =
                            header.Value.ToArray();
                }

                foreach (var header in response.Content.Headers)
                {
                    if (!SkipHeader(header.Key))
                        context.Response.Headers[header.Key] =
                            header.Value.ToArray();
                }

                await using var stream =
                    await response.Content.ReadAsStreamAsync(cancellation);

                var buffer = new byte[8192];

                using var pending = new MemoryStream();

                var mediaType =
                    response.Content.Headers.ContentType?.MediaType ?? "";

                var inspect =
                    isGeneration &&
                    (mediaType.Contains("json") ||
                     mediaType.Contains("event-stream")) &&
                    response.Content.Headers.ContentEncoding.Count == 0;

                int read;

                while ((read = await stream.ReadAsync(
                    buffer.AsMemory(), cancellation)) > 0)
                {
                    await context.Response.Body.WriteAsync(
                        buffer.AsMemory(0, read), cancellation);

                    await context.Response.Body.FlushAsync(cancellation);

                    if (!inspect)
                        continue;

                    for (int i = 0; i < read; i++)
                    {
                        if (buffer[i] == 10)
                        {
                            ParseMetrics(
                                Encoding.UTF8.GetString(pending.ToArray()),
                                current, mediaType.Contains("event-stream") || mediaType.Contains("ndjson"));

                            pending.SetLength(0);
                        }
                        else
                        {
                            pending.WriteByte(buffer[i]);
                        }

                        if (pending.Length > 4 * 1024 * 1024)
                        {
                            pending.SetLength(0);
                            inspect = false;
                            break;
                        }
                    }

                    lock (statsLock)
                    {
                        if (ReferenceEquals(stats, current))
                        {
                            current.ElapsedSeconds =
                                timer.Elapsed.TotalSeconds;
                        }
                    }
                }

                if (inspect && pending.Length > 0)
                {
                    ParseMetrics(
                        Encoding.UTF8.GetString(pending.ToArray()),
                        current, mediaType.Contains("event-stream") || mediaType.Contains("ndjson"));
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
            catch (Exception)
            {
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
                    live.Finish(current); try { database.SaveRequest(current with { }); }
                    catch (Exception ex) { app.Logger.LogError(ex, "Database write failed"); }
                }
            }
        });

        MonitorAnalytics.Register(app); MonitorEfficiency.Register(app); app.Services.GetRequiredService<RetentionSettings>().Register(app);

          app.MapGet("/monitor/hardware/current", (HardwareLogger hardware) => Results.Json(hardware.GetCurrent()));
        return app;

        void ParseMetrics(string line, RequestStats target, bool isStreaming)
        {
            line = line.Trim();

            if (line.StartsWith("data:"))
                line = line[5..].Trim();

            if (!line.StartsWith("{"))
                return;

            try
            {
                using var document = JsonDocument.Parse(line);

                var root = document.RootElement; if (isStreaming) live.Observe(target, root);

                lock (statsLock)
                {
                    if (root.TryGetProperty("model", out var model)
                        && model.ValueKind == JsonValueKind.String)
                    {
                        target.Model = model.GetString();
                    }

                    // Native Ollama API: token counts.

                    if (root.TryGetProperty(
                            "prompt_eval_count", out var prompt)
                        && prompt.TryGetInt64(out var promptCount))
                    {
                        target.PromptTokens = promptCount;
                    }

                    if (root.TryGetProperty(
                            "eval_count", out var output)
                        && output.TryGetInt64(out var outputCount))
                    {
                        target.OutputTokens = outputCount;
                    }

                    // Native Ollama API: cached tokens.

                    if (root.TryGetProperty(
                            "prompt_eval_cached_count", out var cached)
                        && cached.TryGetInt64(out var cachedCount))
                    {
                        target.CachedTokens = cachedCount;
                    }

                    // Native Ollama API: prompt speed.

                    if (root.TryGetProperty(
                            "prompt_eval_duration", out var pd)
                        && pd.TryGetDouble(out var promptDuration)
                        && promptDuration > 0)
                    {
                        target.PromptTokensPerSecond =
                            target.PromptTokens * 1e9 / promptDuration;
                    }

                    // Native Ollama API: generation speed.

                    if (root.TryGetProperty(
                            "eval_duration", out var ed)
                        && ed.TryGetDouble(out var evalDuration)
                        && evalDuration > 0)
                    {
                        target.GenerationTokensPerSecond =
                            target.OutputTokens * 1e9 / evalDuration;
                    }

                    // OpenAI-compatible API: token counts.

                    if (root.TryGetProperty("usage", out var usage)
                        && usage.ValueKind == JsonValueKind.Object)
                    {
                        if (usage.TryGetProperty(
                                "prompt_tokens", out var pt)
                            && pt.TryGetInt64(out var p))
                        {
                            target.PromptTokens = p;
                        }

                        if (usage.TryGetProperty(
                                "completion_tokens", out var ct)
                            && ct.TryGetInt64(out var c))
                        {
                            target.OutputTokens = c;
                        }

                        if (usage.TryGetProperty(
                                "total_tokens", out var tt)
                            && tt.TryGetInt64(out var total))
                        {
                            target.TotalTokens = total;
                        }

                        if (usage.TryGetProperty(
                                "prompt_tokens_details", out var details)
                            && details.ValueKind == JsonValueKind.Object)
                        {
                            if (details.TryGetProperty(
                                    "cached_tokens", out var cache)
                                && cache.TryGetInt64(out var cacheCount))
                            {
                                target.CachedTokens = cacheCount;
                            }
                        }
                    }

                    // OpenAI-compatible API: exact timing metrics.

                    if (root.TryGetProperty(
                            "timings", out var timings)
                        && timings.ValueKind == JsonValueKind.Object)
                    {
                        if (timings.TryGetProperty(
                                "prompt_per_second", out var pps)
                            && pps.TryGetDouble(out var promptSpeed))
                        {
                            target.PromptTokensPerSecond = promptSpeed;
                        }

                        if (timings.TryGetProperty(
                                "predicted_per_second", out var gps)
                            && gps.TryGetDouble(out var generationSpeed))
                        {
                            target.GenerationTokensPerSecond =
                                generationSpeed;
                        }
                    }

                    // Total tokens fallback.

                    if (target.TotalTokens == 0)
                    {
                        target.TotalTokens =
                            target.PromptTokens + target.OutputTokens;
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore invalid or incomplete JSON events.
            }
            catch (InvalidOperationException)
            {
                // Ignore unexpected metric types.
            }
        }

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





















