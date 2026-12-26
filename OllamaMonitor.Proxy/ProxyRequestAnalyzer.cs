
using System;
using System.Text.Json;

public enum ProxyApiType
{
    Unknown,
    Native,
    OpenAI
}

public enum ProxyOperation
{
    Unknown,
    Generation,
    Embedding,
    ModelManagement,
    ModelLoad,
    ModelUnload,
    Information
}

public sealed record ProxyRequestInfo
{
    public ProxyApiType ApiType { get; init; }
    public ProxyOperation Operation { get; init; }
    public string? Model { get; init; }
    public bool? Streaming { get; init; }
    public bool? IncludeUsage { get; init; }
    public bool HasTools { get; init; }
    public bool ValidJson { get; init; }

    public bool IsGeneration =>
        Operation == ProxyOperation.Generation;
}

public static class ProxyRequestAnalyzer
{
    public static ProxyRequestInfo Analyze(
        string path,
        string method,
        ReadOnlyMemory<byte> body)
    {
        path = path.TrimEnd('/').ToLowerInvariant();
        method = method.ToUpperInvariant();

        var api = path.StartsWith("/api/")
            ? ProxyApiType.Native
            : path.StartsWith("/v1/")
                ? ProxyApiType.OpenAI
                : ProxyApiType.Unknown;

        var operation = Classify(path, method);

        var result = new ProxyRequestInfo
        {
            ApiType = api,
            Operation = operation
        };

        if (body.IsEmpty)
            return result;

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return result;

            bool? streaming = ReadBoolean(root, "stream");

            if (!streaming.HasValue &&
                operation == ProxyOperation.Generation)
            {
                streaming = api switch
                {
                    ProxyApiType.Native => true,
                    ProxyApiType.OpenAI => false,
                    _ => null
                };
            }

            bool? includeUsage = null;

            if (root.TryGetProperty(
                    "stream_options", out var options) &&
                options.ValueKind == JsonValueKind.Object)
            {
                includeUsage =
                    ReadBoolean(options, "include_usage");
            }

            bool hasTools =
                root.TryGetProperty("tools", out var tools) &&
                tools.ValueKind == JsonValueKind.Array &&
                tools.GetArrayLength() > 0;

            if (api == ProxyApiType.Native &&
                operation == ProxyOperation.Generation)
            {
                bool emptyInput = path switch
                {
                    "/api/generate" =>
                        IsEmptyGenerateInput(root),

                    "/api/chat" =>
                        IsEmptyChatInput(root),

                    _ => false
                };

                if (emptyInput && !hasTools)
                {
                    operation = IsZeroKeepAlive(root)
                        ? ProxyOperation.ModelUnload
                        : ProxyOperation.ModelLoad;
                }
            }

            return result with
            {
                Operation = operation,
                Model = ReadString(root, "model"),
                Streaming = streaming,
                IncludeUsage = includeUsage,
                HasTools = hasTools,
                ValidJson = true
            };
        }
        catch (JsonException)
        {
            return result;
        }
    }

    private static ProxyOperation Classify(
        string path,
        string method)
    {
        if (method == "POST")
        {
            return path switch
            {
                "/api/chat" or
                "/api/generate" or
                "/v1/chat/completions" or
                "/v1/completions" or
                "/v1/responses"
                    => ProxyOperation.Generation,

                "/api/embed" or
                "/api/embeddings" or
                "/v1/embeddings"
                    => ProxyOperation.Embedding,

                "/api/pull" or
                "/api/push" or
                "/api/create" or
                "/api/copy" or
                "/api/delete"
                    => ProxyOperation.ModelManagement,

                "/api/show"
                    => ProxyOperation.Information,

                _ => ProxyOperation.Unknown
            };
        }

        if (method == "DELETE" &&
            path == "/api/delete")
        {
            return ProxyOperation.ModelManagement;
        }

        if (method == "GET")
        {
            if (path == "/api/tags" ||
                path == "/api/ps" ||
                path == "/api/version" ||
                path == "/v1/models" ||
                path.StartsWith("/v1/models/"))
            {
                return ProxyOperation.Information;
            }
        }

        return ProxyOperation.Unknown;
    }

    private static bool IsEmptyGenerateInput(
        JsonElement root)
    {
        return IsMissingOrEmpty(root, "prompt") &&
               IsMissingOrEmpty(root, "images") &&
               IsMissingOrEmpty(root, "suffix") &&
               IsMissingOrEmpty(root, "context") &&
               IsMissingOrEmpty(root, "system") &&
               IsMissingOrEmpty(root, "template");
    }

    private static bool IsEmptyChatInput(
        JsonElement root)
    {
        return IsMissingOrEmpty(root, "messages");
    }

    private static bool IsMissingOrEmpty(
        JsonElement root,
        string name)
    {
        if (!root.TryGetProperty(name, out var value))
            return true;

        return value.ValueKind switch
        {
            JsonValueKind.Null => true,
            JsonValueKind.String =>
                string.IsNullOrEmpty(value.GetString()),
            JsonValueKind.Array =>
                value.GetArrayLength() == 0,
            _ => false
        };
    }

    private static bool IsZeroKeepAlive(
        JsonElement root)
    {
        if (!root.TryGetProperty(
                "keep_alive", out var value))
            return false;

        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetDouble(out var number)
                && number == 0;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString()?.Trim() is
                "0" or "0s" or "0m" or "0h" or "0ms";
        }

        return false;
    }

    private static string? ReadString(
        JsonElement root,
        string name)
    {
        return root.TryGetProperty(name, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool? ReadBoolean(
        JsonElement root,
        string name)
    {
        if (!root.TryGetProperty(name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }
}
