using System.Security.Cryptography;
using System.Text.Json;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.AdapterSupport;

internal static class EmbeddedAssets
{
    public static void Collect(IEnumerable<string> jsonlPaths, string stage, List<FileReference> files, CancellationToken token)
    {
        foreach (var path in jsonlPaths)
        {
            using var input = new JsonlFile(path, SnapshotFiles.MaximumBytes, token, 32_000_000);
            foreach (var line in input.Lines(token))
            {
                if (line.Oversized) throw new InvalidDataException("内嵌附件所在行过大。");
                if (string.IsNullOrWhiteSpace(line.Text)) continue;
                using var json = JsonDocument.Parse(line.Text);
                Visit(json.RootElement, line.Number);
            }
        }
        void Visit(JsonElement value, int line)
        {
            token.ThrowIfCancellationRequested();
            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in value.EnumerateObject())
                    if (p.Name is "image_url" or "url" or "file_url" or "data" && p.Value.ValueKind == JsonValueKind.String)
                        Extract(p.Value.GetString()!, line);
                    else if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Visit(p.Value, line);
            }
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var child in value.EnumerateArray()) Visit(child, line);
        }
        void Extract(string value, int line)
        {
            if (!value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;
            var comma = value.IndexOf(',');
            if (comma < 0 || !value[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return;
            var bytes = Convert.FromBase64String(value[(comma + 1)..]);
            if (bytes.Length > 24 * 1024 * 1024) throw new InvalidDataException("内嵌附件超过 24 MiB。");
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var extension = value[..comma].ToLowerInvariant() switch
            {
                "data:image/png;base64" => ".png", "data:image/jpeg;base64" => ".jpg",
                "data:image/webp;base64" => ".webp", "data:application/pdf;base64" => ".pdf", _ => ".bin",
            };
            var target = Path.Combine(stage, "embedded-" + hash + extension);
            if (!File.Exists(target)) File.WriteAllBytes(target, bytes);
            if (!files.Any(f => f.LocalPath == target))
                files.Add(new("内嵌附件 " + hash[..12] + extension, target, FileReferenceKind.Attachment, FileAvailability.Present, line));
        }
    }
}
