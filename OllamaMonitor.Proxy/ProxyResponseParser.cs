
using System;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed record ProxyParsedEvent(
    string? ClientLine,
    bool ValidJson,
    bool HasUsage,
    bool HasTimings,
    bool IsDone,
    bool Suppressed);

public static class ProxyResponseParser
{
    public static ProxyParsedEvent Parse(
        string line,
        bool hideInjectedUsage,
        Action<JsonElement>? observe = null)
    {
        var original = new ProxyParsedEvent(
            line, false, false, false, false, false);

        string trimmed = line.Trim();

        if (trimmed.Length == 0)
            return original;

        bool isSse = trimmed.StartsWith(
            "data:", StringComparison.Ordinal);

        string payload = isSse
            ? trimmed[5..].Trim()
            : trimmed;

        if (payload == "[DONE]")
        {
            return original with
            {
                IsDone = true
            };
        }

        if (!payload.StartsWith("{"))
            return original;

        try
        {
            using var document =
                JsonDocument.Parse(payload);

            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return original;

            bool hasUsage =
                root.TryGetProperty("usage", out var usage) &&
                usage.ValueKind == JsonValueKind.Object;

            bool hasTimings =
                root.TryGetProperty("timings", out var timings) &&
                timings.ValueKind == JsonValueKind.Object;

            bool isDone =
                root.TryGetProperty("done", out var done) &&
                done.ValueKind == JsonValueKind.True;

            // Observe the original upstream event before
            // removing any internally requested metrics.
            observe?.Invoke(root);

            var result = original with
            {
                ValidJson = true,
                HasUsage = hasUsage,
                HasTimings = hasTimings,
                IsDone = isDone
            };

            if (!hideInjectedUsage || !isSse)
                return result;

            bool hasUsageProperty =
                root.TryGetProperty("usage", out _);

            bool hasTimingsProperty =
                root.TryGetProperty("timings", out _);

            if (!hasUsageProperty && !hasTimingsProperty)
                return result;

            // Suppress only recognized usage-only events.
            // Never discard an event containing generated
            // content, reasoning or tool calls.
            if (hasUsage && IsUsageOnlyEvent(root))
            {
                return result with
                {
                    ClientLine = null,
                    Suppressed = true
                };
            }

            var node = JsonNode.Parse(payload)
                as JsonObject;

            if (node == null)
                return result;

            node.Remove("usage");
            node.Remove("timings");

            return result with
            {
                ClientLine = "data: " + node.ToJsonString()
            };
        }
        catch (JsonException)
        {
            return original;
        }
        catch (InvalidOperationException)
        {
            return original;
        }
        catch (ArgumentException)
        {
            return original;
        }
    }

    private static bool IsUsageOnlyEvent(
        JsonElement root)
    {
        if (!root.TryGetProperty(
                "choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() != 0)
        {
            return false;
        }

        // Preserve events containing unknown extensions.
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is not (
                "id" or
                "object" or
                "created" or
                "model" or
                "system_fingerprint" or
                "service_tier" or
                "choices" or
                "usage" or
                "timings"))
            {
                return false;
            }
        }

        return true;
    }
}
