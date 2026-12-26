
using System;
using System.Text.Json;

public enum ProxyMetricSource
{
    Unavailable,
    OllamaNative,
    OpenAIUsage,
    OpenAITimings,
    Derived,
    Estimated
}

public sealed record ProxyMetric<T>(
    T? Value,
    ProxyMetricSource Source)
    where T : struct
{
    public bool Available => Value.HasValue;
}

public sealed class ProxyMetricsCollector
{
    public string? Model { get; private set; }

    public ProxyMetric<long> PromptTokens
        { get; private set; } = Missing<long>();

    public ProxyMetric<long> OutputTokens
        { get; private set; } = Missing<long>();

    public ProxyMetric<long> TotalTokens
        { get; private set; } = Missing<long>();

    public ProxyMetric<long> CachedTokens
        { get; private set; } = Missing<long>();

    public ProxyMetric<long> ReasoningTokens
        { get; private set; } = Missing<long>();

    public ProxyMetric<double> PromptSpeed
        { get; private set; } = Missing<double>();

    public ProxyMetric<double> GenerationSpeed
        { get; private set; } = Missing<double>();

    public ProxyMetric<double> PromptDuration
        { get; private set; } = Missing<double>();

    public ProxyMetric<double> GenerationDuration
        { get; private set; } = Missing<double>();

    public ProxyMetric<double> LoadDuration
        { get; private set; } = Missing<double>();

    public ProxyMetric<double> TotalDuration
        { get; private set; } = Missing<double>();

    public bool HasNativeMetrics { get; private set; }

    public bool HasOpenAIUsage { get; private set; }

    public bool HasOpenAITimings { get; private set; }

    private bool _explicitTotal;

    public void Observe(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return;

        if (root.TryGetProperty("model", out var model) &&
            model.ValueKind == JsonValueKind.String)
        {
            Model = model.GetString();
        }

        ReadNative(root);
        ReadOpenAI(root);
        UpdateDerivedMetrics();
    }

    private void ReadNative(JsonElement root)
    {
        const ProxyMetricSource source =
            ProxyMetricSource.OllamaNative;

        if (ReadLong(root, "prompt_eval_count")
            is long prompt)
        {
            PromptTokens = new(prompt, source);
            HasNativeMetrics = true;
        }

        if (ReadLong(root, "eval_count")
            is long output)
        {
            OutputTokens = new(output, source);
            HasNativeMetrics = true;
        }

        if (ReadLong(root, "prompt_eval_cached_count")
            is long cached)
        {
            CachedTokens = new(cached, source);
            HasNativeMetrics = true;
        }

        if (ReadDouble(root, "prompt_eval_duration")
            is double promptNs)
        {
            PromptDuration = new(
                promptNs / 1e9, source);

            HasNativeMetrics = true;
        }

        if (ReadDouble(root, "eval_duration")
            is double generationNs)
        {
            GenerationDuration = new(
                generationNs / 1e9, source);

            HasNativeMetrics = true;
        }

        if (ReadDouble(root, "load_duration")
            is double loadNs)
        {
            LoadDuration = new(loadNs / 1e9, source);
            HasNativeMetrics = true;
        }

        if (ReadDouble(root, "total_duration")
            is double totalNs)
        {
            TotalDuration = new(totalNs / 1e9, source);
            HasNativeMetrics = true;
        }
    }

    private void ReadOpenAI(JsonElement root)
    {
        const ProxyMetricSource usageSource =
            ProxyMetricSource.OpenAIUsage;

        const ProxyMetricSource timingSource =
            ProxyMetricSource.OpenAITimings;

        if (root.TryGetProperty("usage", out var usage) &&
            usage.ValueKind == JsonValueKind.Object)
        {
            HasOpenAIUsage = true;

            if (ReadLong(usage, "prompt_tokens")
                is long prompt)
            {
                PromptTokens = new(prompt, usageSource);
            }

            if (ReadLong(usage, "completion_tokens")
                is long output)
            {
                OutputTokens = new(output, usageSource);
            }

            if (ReadLong(usage, "total_tokens")
                is long total)
            {
                TotalTokens = new(total, usageSource);
                _explicitTotal = true;
            }

            if (usage.TryGetProperty(
                    "prompt_tokens_details", out var details))
            {
                if (ReadLong(details, "cached_tokens")
                    is long cached)
                {
                    CachedTokens = new(cached, usageSource);
                }
            }

            if (usage.TryGetProperty(
                    "completion_tokens_details",
                    out var completionDetails))
            {
                if (ReadLong(
                        completionDetails,
                        "reasoning_tokens") is long reasoning)
                {
                    ReasoningTokens = new(
                        reasoning, usageSource);
                }
            }
        }

        if (root.TryGetProperty("timings", out var timings) &&
            timings.ValueKind == JsonValueKind.Object)
        {
            HasOpenAITimings = true;

            if (ReadDouble(timings, "prompt_per_second")
                is double promptSpeed)
            {
                PromptSpeed = new(
                    promptSpeed, timingSource);
            }

            if (ReadDouble(timings, "predicted_per_second")
                is double generationSpeed)
            {
                GenerationSpeed = new(
                    generationSpeed, timingSource);
            }

            if (ReadDouble(timings, "prompt_ms")
                is double promptMs)
            {
                PromptDuration = new(
                    promptMs / 1000.0, timingSource);
            }

            if (ReadDouble(timings, "predicted_ms")
                is double generationMs)
            {
                GenerationDuration = new(
                    generationMs / 1000.0, timingSource);
            }
        }
    }

    private void UpdateDerivedMetrics()
    {
        if (!_explicitTotal &&
            PromptTokens.Value is long prompt &&
            OutputTokens.Value is long output &&
            prompt <= long.MaxValue - output)
        {
            TotalTokens = new(
                prompt + output,
                ProxyMetricSource.Derived);
        }

        if (PromptSpeed.Source !=
                ProxyMetricSource.OpenAITimings &&
            PromptTokens.Value is long promptCount &&
            PromptDuration.Value is double promptSeconds &&
            PromptDuration.Source ==
                ProxyMetricSource.OllamaNative &&
            PromptTokens.Source ==
                ProxyMetricSource.OllamaNative &&
            promptSeconds > 0)
        {
            double speed = promptCount / promptSeconds;

            if (double.IsFinite(speed))
            {
                PromptSpeed = new(
                    speed, ProxyMetricSource.Derived);
            }
        }

        if (GenerationSpeed.Source !=
                ProxyMetricSource.OpenAITimings &&
            OutputTokens.Value is long outputCount &&
            GenerationDuration.Value is double generationSeconds &&
            GenerationDuration.Source ==
                ProxyMetricSource.OllamaNative &&
            OutputTokens.Source ==
                ProxyMetricSource.OllamaNative &&
            generationSeconds > 0)
        {
            double speed = outputCount / generationSeconds;

            if (double.IsFinite(speed))
            {
                GenerationSpeed = new(
                    speed, ProxyMetricSource.Derived);
            }
        }
    }

    public ProxyMetric<double> GetEndToEndThroughput(
        double elapsedSeconds)
    {
        if (OutputTokens.Value is not long tokens ||
            !double.IsFinite(elapsedSeconds) ||
            elapsedSeconds <= 0)
        {
            return Missing<double>();
        }

        double rate = tokens / elapsedSeconds;

        return double.IsFinite(rate)
            ? new ProxyMetric<double>(
                rate, ProxyMetricSource.Derived)
            : Missing<double>();
    }

    private static ProxyMetric<T> Missing<T>()
        where T : struct
    {
        return new ProxyMetric<T>(
            null, ProxyMetricSource.Unavailable);
    }

    private static long? ReadLong(
        JsonElement element,
        string name)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out long number) &&
            number >= 0)
        {
            return number;
        }

        return null;
    }

    private static double? ReadDouble(
        JsonElement element,
        string name)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out double number) &&
            double.IsFinite(number) &&
            number >= 0)
        {
            return number;
        }

        return null;
    }
}
