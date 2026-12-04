using System.Text.RegularExpressions;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.AdapterSupport;

internal sealed class FileReferences(int maximum = 1000)
{
    private readonly List<FileReference> _files = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private static readonly Regex MarkdownLink = new(@"!?\[[^\]\r\n]{0,300}\]\((?<path><[^>\r\n]+>|[^)\r\n]{1,2048})\)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex LineSuffix = new(@":\d+(?::\d+)?(?:-\d+)?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    public IReadOnlyList<FileReference> Files => _files.AsReadOnly();
    public bool IsLimited { get; private set; }

    public void FromText(string text, string cwd, int line)
    {
        try
        {
            foreach (Match match in MarkdownLink.Matches(text))
            {
                var value = match.Groups["path"].Value.Trim('<', '>');
                if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile) continue;
                if (value.StartsWith('#') || (!value.Contains('/') && !value.Contains('\\') && !Path.HasExtension(value))) continue;
                Add(value, FileReferenceKind.MessageLink, cwd, line);
            }
        }
        catch (RegexMatchTimeoutException) { IsLimited = true; }
    }

    public void Add(string value, FileReferenceKind kind, string cwd, int line)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (_files.Count >= maximum) { IsLimited = true; return; }
        var original = value;
        string? local = null;
        var availability = FileAvailability.Unresolved;
        try
        {
            if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                original = "内嵌图片（内容保存在原始记录中）";
                availability = FileAvailability.Embedded;
            }
            else
            {
                if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
                {
                    if (uri.IsFile) value = uri.LocalPath;
                    else { availability = FileAvailability.Remote; AddResult(); return; }
                }
                if (kind == FileReferenceKind.MessageLink)
                {
                    value = Uri.UnescapeDataString(value);
                    value = LineSuffix.Replace(value, "");
                }
                // Merely previewing a history must not initiate remote filesystem access.
                if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal))
                    availability = FileAvailability.Remote;
                else if ((OperatingSystem.IsWindows() && value.StartsWith('/')) ||
                         (!OperatingSystem.IsWindows() && value.Length > 2 && char.IsLetter(value[0]) && value[1] == ':'))
                    availability = FileAvailability.Unresolved;
                else if (Path.IsPathFullyQualified(value) || Path.IsPathFullyQualified(cwd))
                {
                    local = Path.GetFullPath(Path.IsPathFullyQualified(value) ? value : Path.Combine(cwd, value));
                    if (local.StartsWith(@"\\", StringComparison.Ordinal) || local.StartsWith("//", StringComparison.Ordinal))
                    { local = null; availability = FileAvailability.Remote; }
                    else availability = File.Exists(local) ? FileAvailability.Present : FileAvailability.Missing;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or RegexMatchTimeoutException)
        { availability = FileAvailability.Unresolved; }
        AddResult();

        void AddResult()
        {
            var keyPath = local ?? original;
            if (OperatingSystem.IsWindows() && local is not null) keyPath = keyPath.ToUpperInvariant();
            var key = $"{kind}:{keyPath}" + (availability == FileAvailability.Embedded ? $":{line}" : "");
            if (_seen.Add(key)) _files.Add(new(original, local, kind, availability, line));
        }
    }
}
