
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;

public sealed class LiveInference
{
    private readonly object _sync = new();

    private readonly Dictionary<RequestStats, Session>
        _active = new(ReferenceEqualityComparer.Instance);

    private object? _last; private readonly TokenCalibration _calibration = new();

    private sealed class Session
    {
        public Stopwatch Timer { get; } =
            Stopwatch.StartNew();

        public double? FirstTokenSeconds;

        public long Chunks;

        public long Characters;

        public string? Model; public string? Endpoint;

        public Queue<double> RecentChunks { get; } =
            new();
    }

    public void Register(WebApplication app)
    {
        app.MapGet("/monitor/live", () =>
            Results.Json(Snapshot())); app.MapGet("/monitor/calibration", () => Results.Json(_calibration.GetAll()));
    }

    public void Start(RequestStats request)
    {
        lock (_sync)
        {
            _active[request] = new Session { Endpoint = request.Endpoint };
        }
    }

    public void Observe(
        RequestStats request,
        JsonElement root)
    {
        lock (_sync)
        {
            if (!_active.TryGetValue(
                request, out var session))
            {
                return;
            }

            if (root.TryGetProperty(
                "model", out var model) &&
                model.ValueKind == JsonValueKind.String)
            {
                session.Model = model.GetString();
            }

            long characters = CountCharacters(root);

            if (characters <= 0)
                return;

            double now =
                session.Timer.Elapsed.TotalSeconds;

            session.FirstTokenSeconds ??= now;

            session.Chunks++;
            session.Characters += characters;

            session.RecentChunks.Enqueue(now);

            Trim(session, now);
        }
    }

    public void Finish(RequestStats request)
    {
        lock (_sync)
        {
            if (!_active.Remove(
                request, out var session))
            {
                return;
            }
	     if (request.Status == "Completed" &&
    request.GenerationTokensPerSecond > 0 &&
    session.Chunks > 1)
{
    try
    {
        _calibration.AddSample(
            request.Model ?? session.Model,
            request.Endpoint,
            request.OutputTokens,
            session.Chunks);
    }
    catch (Exception ex)
    {
        Debug.WriteLine(
            "Calibration error: " + ex.Message);
    }
}
            request.TimeToFirstTokenSeconds = session.FirstTokenSeconds; _last = new
            {
                status = request.Status,

                model = request.Model ??
                    session.Model,

                elapsed_seconds =
                    request.ElapsedSeconds,

                ttft_seconds =
                    session.FirstTokenSeconds,

                output_tokens =
                    request.OutputTokens,

                prompt_tokens =
                    request.PromptTokens,

                generation_speed =
                    request.GenerationTokensPerSecond,

                prompt_speed =
                    request.PromptTokensPerSecond,

                received_chunks =
                    session.Chunks,

                received_characters =
                    session.Characters
            };
        }
    }

    private object Snapshot()
    {
        lock (_sync)
        {
            var sessions = _active.Values
                .Select(session =>
                {
                    double elapsed =
                        session.Timer.Elapsed.TotalSeconds;

                    Trim(session, elapsed);

                    double generationSeconds =
                        session.FirstTokenSeconds.HasValue
                            ? Math.Max(0,
                                elapsed -
                                session.FirstTokenSeconds.Value)
                            : 0;

                    var calibration = _calibration.Get(session.Model, session.Endpoint); double window = Math.Min(
                        2, generationSeconds);

                    double? currentRate =
                        window >= 0.25
                            ? session.RecentChunks.Count /
                              window
                            : null;

                    double? averageRate =
                        generationSeconds > 0
                            ? Math.Max(0,
                                session.Chunks - 1) /
                              generationSeconds
                            : null;

                    return new
                    {
                        model = session.Model,

                        status =
                            session.FirstTokenSeconds.HasValue
                                ? "Generating"
                                : "Processing",

                        elapsed_seconds = elapsed,

                        generation_seconds =
                            generationSeconds,

                        ttft_seconds =
                            session.FirstTokenSeconds,

                        received_chunks =
                            session.Chunks,

                        received_characters =
                            session.Characters,

                        current_chunks_per_second =
                            currentRate,

                        estimated_output_tokens = session.Chunks * calibration?.Factor, estimated_generation_speed = currentRate * calibration?.Factor, estimated_average_speed = averageRate * calibration?.Factor, calibration_factor = calibration?.Factor, calibration_samples = calibration?.Samples ?? 0, average_chunks_per_second =
                            averageRate
                    };
                })
                .ToArray();

            return new
            {
                status = sessions.Length == 0
                    ? "Idle"
                    : sessions.Any(s =>
                        s.status == "Generating")
                            ? "Generating"
                            : "Processing",

                active_requests = sessions.Length,

                sessions,

                last_completed = _last
            };
        }
    }

    private static void Trim(
        Session session,
        double now)
    {
        while (session.RecentChunks.Count > 0 &&
               session.RecentChunks.Peek() < now - 2)
        {
            session.RecentChunks.Dequeue();
        }
    }

    private static long StringLength(
        JsonElement element,
        string name)
    {
        if (element.ValueKind ==
                JsonValueKind.Object &&
            element.TryGetProperty(
                name, out var value) &&
            value.ValueKind ==
                JsonValueKind.String)
        {
            return value.GetString()?.Length ?? 0;
        }

        return 0;
    }

    private static long CountCharacters(
        JsonElement root)
    {
        long count =
            StringLength(root, "response") +
            StringLength(root, "thinking");

        if (root.TryGetProperty(
            "message", out var message))
        {
            count +=
                StringLength(message, "content") +
                StringLength(message, "thinking");
        }

        if (root.TryGetProperty(
            "choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array)
        {
            foreach (var choice in
                choices.EnumerateArray())
            {
                count += StringLength(choice, "text");

                if (choice.TryGetProperty(
                    "delta", out var delta))
                {
                    count +=
                        StringLength(delta, "content") +
                        StringLength(delta, "reasoning") +
                        StringLength(delta, "reasoning_content") +
                        StringLength(delta, "thinking");

                    if (delta.ValueKind ==
                            JsonValueKind.Object &&
                        delta.TryGetProperty(
                            "tool_calls", out var calls) &&
                        calls.ValueKind ==
                            JsonValueKind.Array)
                    {
                        foreach (var call in
                            calls.EnumerateArray())
                        {
                            if (call.TryGetProperty(
                                "function", out var function))
                            {
                                count += StringLength(
                                    function, "arguments");
                            }
                        }
                    }
                }
            }
        }

        return count;
    }
}






