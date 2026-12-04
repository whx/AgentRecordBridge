using System.Text;
using System.Text.Json;

namespace AgentRecordBridge.Adapters.Antigravity;

internal static class AntigravityInstallation
{
    /// <summary>Informational first-party package metadata. Electron's file version is not the app version.</summary>
    public static string? Version(string binary)
    {
        try
        {
            for (var parent = new DirectoryInfo(Path.GetDirectoryName(binary)!); parent is not null; parent = parent.Parent)
            {
                if (!string.Equals(parent.Name, "resources", StringComparison.OrdinalIgnoreCase)) continue;
                var plain = Path.Combine(parent.FullName, "app", "package.json");
                if (File.Exists(plain) && new FileInfo(plain).Length < 1024 * 1024)
                { using var doc = JsonDocument.Parse(File.ReadAllBytes(plain)); return Valid(doc.RootElement.Text("version")); }
                var asar = Path.Combine(parent.FullName, "app.asar");
                if (!File.Exists(asar)) return null;
                using var stream = File.OpenRead(asar);
                using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
                var header = reader.ReadBytes(16);
                if (header.Length != 16) return null;
                var jsonLength = BitConverter.ToUInt32(header, 12);
                var dataOffset = 8L + BitConverter.ToUInt32(header, 4);
                if (jsonLength > 16 * 1024 * 1024 || dataOffset < 16L + jsonLength) return null;
                using var directory = JsonDocument.Parse(reader.ReadBytes((int)jsonLength));
                var package = directory.RootElement.Object("files").Object("package.json");
                var size = package.Int("size");
                if (size is <= 0 or > 1024 * 1024 || !long.TryParse(package.Text("offset"), out var offset) || offset < 0 || dataOffset + offset > stream.Length - size) return null;
                stream.Position = dataOffset + offset;
                using var metadata = JsonDocument.Parse(reader.ReadBytes(size));
                return Valid(metadata.RootElement.Text("version"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { }
        return null;
        static string? Valid(string version) => version.Length is > 0 and < 100 && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ? version : null;
    }
}
