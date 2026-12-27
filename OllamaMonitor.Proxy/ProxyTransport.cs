using System.Net;
using System.Text;
using System.Text.Json;

internal static class ProxyTransport
{
    private const int MaxBodyBytes = 4 * 1024 * 1024;
    private const int MaxEventBytes = 4 * 1024 * 1024;

    internal sealed record PreparedRequest(
        HttpContent? Content, ProxyRequestInfo Info, bool HideInjectedUsage);

    internal static async Task<PreparedRequest> PrepareAsync(
        HttpRequest request, CancellationToken cancellation)
    {
        string path = request.Path.ToString();
        string method = request.Method;
        var info = ProxyRequestAnalyzer.Analyze(path, method, ReadOnlyMemory<byte>.Empty);
        bool hasBody = request.ContentLength > 0 ||
            request.Headers.ContainsKey("Transfer-Encoding") ||
            HttpMethods.IsPost(method) || HttpMethods.IsPut(method) ||
            HttpMethods.IsPatch(method) ||
            (HttpMethods.IsDelete(method) && request.ContentLength != 0);

        if (!hasBody)
            return new(null, info, false);

        if (!info.IsGeneration ||
            request.ContentLength > MaxBodyBytes ||
            request.Headers.ContainsKey("Content-Encoding"))
        {
            return new(new StreamContent(request.Body), info, false);
        }

        // Read only a bounded prefix. For large or unknown-size bodies,
        // replay the prefix and stream the rest without losing any bytes.
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (buffer.Length <= MaxBodyBytes)
        {
            int length = (int)Math.Min(chunk.Length, MaxBodyBytes + 1L - buffer.Length);
            if (length == 0) break;
            int n = await request.Body.ReadAsync(chunk.AsMemory(0, length), cancellation);
            if (n == 0)
            {
                byte[] original = buffer.ToArray();
                info = ProxyRequestAnalyzer.Analyze(path, method, original);
                var result = ProxyRequestTransformer.Transform(path, info, original);
                return new(new ByteArrayContent(result.Body.ToArray()), info,
                    result.HideInjectedUsage);
            }
            buffer.Write(chunk, 0, n);
        }

        return new(new PrefixContent(buffer.ToArray(), request.Body), info, false);
    }

    private sealed class PrefixContent(byte[] prefix, Stream remainder) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(prefix.AsMemory(), cancellationToken);
            await remainder.CopyToAsync(stream, cancellationToken);
        }
    }

    internal static async Task CopyAsync(
        Stream upstream, Stream downstream, string mediaType,
        bool inspect, bool hideUsage, Action<JsonElement, bool> observe,
        CancellationToken cancellation)
    {
        bool sse = mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase);
        bool ndjson = mediaType.Contains("ndjson", StringComparison.OrdinalIgnoreCase);
        bool streaming = sse || ndjson;
        bool filter = inspect && sse && hideUsage;
        var bytes = new byte[8192];
        using var pending = new MemoryStream();
        bool oversized = false;
        int lineBytes = 0;
        bool lineOnlyCr = true;

        async Task WriteAsync(ReadOnlyMemory<byte> data)
        {
            if (data.Length == 0) return;
            await downstream.WriteAsync(data, cancellation);
            await downstream.FlushAsync(cancellation);
        }

        async Task FinishFrameAsync()
        {
            if (!oversized && pending.Length > 0)
            {
                byte[] frame = pending.ToArray();
                if (sse)
                {
                    byte[]? filtered = InspectSse(frame, filter, root => observe(root, true));
                    if (filter && filtered != null) await WriteAsync(filtered);
                }
                else
                {
                    ProxyResponseParser.Parse(Encoding.UTF8.GetString(frame), false,
                        root => observe(root, streaming));
                }
            }
            pending.SetLength(0);
            oversized = false;
        }

        int count;
        while ((count = await upstream.ReadAsync(bytes.AsMemory(), cancellation)) > 0)
        {
            if (!filter) await WriteAsync(bytes.AsMemory(0, count));
            if (!inspect) continue;

            if (!streaming)
            {
                if (!oversized && pending.Length + count <= MaxEventBytes)
                    pending.Write(bytes, 0, count);
                else
                {
                    pending.SetLength(0);
                    oversized = true;
                }
                continue;
            }

            // SSE is framed by a blank line. NDJSON by each newline.
            // Preserve the actual UTF-8 bytes and line endings for untouched frames.
            int start = 0;
            for (int i = 0; i < count; i++)
            {
                byte value = bytes[i];
                if (value != 10)
                {
                    if (lineBytes < 2) lineBytes++;
                    if (value != 13) lineOnlyCr = false;
                    continue;
                }

                bool blank = lineBytes == 0 || (lineBytes == 1 && lineOnlyCr);
                bool boundary = !sse || blank;
                lineBytes = 0;
                lineOnlyCr = true;
                await AppendAsync(start, i - start + 1);
                start = i + 1;
                if (boundary)
                    await FinishFrameAsync();
            }
            if (start < count) await AppendAsync(start, count - start);
        }

        // Handle a final JSON object or a stream ending without a trailing newline.
        await FinishFrameAsync();

        async Task AppendAsync(int offset, int length)
        {
            if (!oversized && pending.Length + length <= MaxEventBytes)
            {
                pending.Write(bytes, offset, length);
                return;
            }
            if (!oversized)
            {
                if (filter) await WriteAsync(pending.ToArray());
                pending.SetLength(0);
                oversized = true;
            }
            if (filter) await WriteAsync(bytes.AsMemory(offset, length));
        }
    }

    private static byte[]? InspectSse(
        byte[] frame, bool filter, Action<JsonElement> observe)
    {
        string original = Encoding.UTF8.GetString(frame);
        string[] lines = original.Split('\n');
        var data = new List<string>();
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd('\r');
            if (line == "data") data.Add("");
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                string value = line[5..];
                if (value.StartsWith(' ')) value = value[1..];
                data.Add(value);
            }
        }
        if (data.Count == 0) return frame;

        string logicalLine = "data: " + string.Join("\n", data);
        var parsed = ProxyResponseParser.Parse(logicalLine, filter, observe);
        if (!filter || (!parsed.Suppressed && parsed.ClientLine == logicalLine))
            return frame;

        // A usage-only event has no generated output. Drop its data fields
        // while preserving comments and any SSE metadata on that event.
        var rewritten = new StringBuilder();
        bool inserted = false;
        bool hasOtherFields = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            string line = raw.TrimEnd('\r');
            bool dataLine = line == "data" || line.StartsWith("data:", StringComparison.Ordinal);
            if (dataLine)
            {
                if (!inserted && !parsed.Suppressed && parsed.ClientLine != null)
                {
                    rewritten.Append(parsed.ClientLine);
                    if (raw.EndsWith('\r')) rewritten.Append('\r');
                    if (i < lines.Length - 1) rewritten.Append('\n');
                    inserted = true;
                }
                continue;
            }
            if (line.Length > 0) hasOtherFields = true;
            rewritten.Append(raw);
            if (i < lines.Length - 1) rewritten.Append('\n');
        }
        if (parsed.Suppressed && !hasOtherFields)
            return null;
        return Encoding.UTF8.GetBytes(rewritten.ToString());
    }
}
