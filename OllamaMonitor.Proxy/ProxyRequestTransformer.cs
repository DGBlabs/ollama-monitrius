
using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed record ProxyTransformResult(
    ReadOnlyMemory<byte> Body,
    bool Modified,
    bool HideInjectedUsage);

public static class ProxyRequestTransformer
{
    public static ProxyTransformResult Transform(
        string path,
        ProxyRequestInfo info,
        ReadOnlyMemory<byte> body)
    {
        var original = new ProxyTransformResult(
            body, false, false);

        if (!info.ValidJson ||
            !info.IsGeneration ||
            info.ApiType != ProxyApiType.OpenAI ||
            info.Streaming != true ||
            info.IncludeUsage == true ||
            body.IsEmpty)
        {
            return original;
        }

        path = path.TrimEnd('/').ToLowerInvariant();

        if (path != "/v1/chat/completions" &&
            path != "/v1/completions")
        {
            return original;
        }

        try
        {
            var root = JsonNode.Parse(
                Encoding.UTF8.GetString(body.Span))
                as JsonObject;

            if (root == null)
                return original;

            JsonObject options;

            if (root.TryGetPropertyValue(
                    "stream_options", out var existing))
            {
                if (existing is not JsonObject obj)
                    return original;

                options = obj;
            }
            else
            {
                options = new JsonObject();
                root["stream_options"] = options;
            }

            if (options.TryGetPropertyValue(
                    "include_usage", out var usage))
            {
                if (usage is not JsonValue value ||
                    !value.TryGetValue<bool>(out _))
                {
                    return original;
                }
            }

            options["include_usage"] = true;

            byte[] transformed =
                JsonSerializer.SerializeToUtf8Bytes(root);

            return new ProxyTransformResult(
                transformed, true, true);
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
}
