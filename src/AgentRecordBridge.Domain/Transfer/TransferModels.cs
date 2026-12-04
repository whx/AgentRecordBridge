using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Domain.Transfer;

/// <summary>A complete bounded capture, separate from the paged UI preview.</summary>
public sealed record RecordCapture(RecordSummary Source, IReadOnlyList<RecordEntry> Entries,
    IReadOnlyList<FileReference> Files, IReadOnlyList<CapturedSource> Sources, IReadOnlyList<ReadNotice> Notices);
public sealed record CapturedSource(string Name, string SnapshotPath);
public sealed record PackageBlob(string Hash, long Length);
public sealed record PackedSource(string Name, PackageBlob Blob);
public sealed record PackedAsset(string OriginalPath, string? SourcePath, string Name, FileReferenceKind Kind,
    string Status, PackageBlob? Blob);
public sealed record PackedRecord(string Key, string AgentId, string NativeId, string Title, string OriginalWorkspace,
    string ProducerVersion, DateTimeOffset? CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<RecordEntry> Entries, IReadOnlyList<PackedAsset> Assets,
    IReadOnlyList<PackedSource> Sources, IReadOnlyList<ReadNotice> Notices);
public sealed record PackageManifest(int FormatVersion, string PackageId, DateTimeOffset CreatedAt,
    IReadOnlyList<PackageBlob> Records, IReadOnlyList<PackageBlob> Blobs);
[Flags]
public enum NativeHistorySupport { None = 0, Reasoning = 1, Tools = 2 }
public sealed record ImportTarget(string AgentId, string Root, bool CanImport, string Description,
    string ConversionRevision = "readable-text-v1", NativeHistorySupport NativeHistory = NativeHistorySupport.None)
{
    /// <summary>Fail before restoring files when an adapter cannot preserve typed history.</summary>
    public void RequireNativeHistory(IEnumerable<RecordEntry> entries)
    {
        foreach (var kind in entries.Select(e => e.Kind).Distinct())
        {
            var required = kind switch
            {
                RecordEntryKind.Reasoning => NativeHistorySupport.Reasoning,
                RecordEntryKind.Tool => NativeHistorySupport.Tools,
                _ => NativeHistorySupport.None,
            };
            if ((NativeHistory & required) != required)
                throw new NotSupportedException($"{AgentId} 尚未验证 {kind} 的原生导入；不能将其降级为普通对话。");
        }
    }
}
/// <summary>Entries retain semantic kinds; the target adapter chooses their verified native representation.</summary>
public sealed record NativeImportRequest(string NativeId, string Root, string Workspace, string Title,
    PackedRecord Record, IReadOnlyList<RecordEntry> Entries);
public sealed record NativeImportResult(string NativeId, string RecordPath, string Message);
public sealed record ImportReceipt(string PackageId, string RecordKey, string TargetAgent, string TargetRoot,
    string NativeId, string Workspace, string State, DateTimeOffset UpdatedAt, string Message,
    string ConversionRevision = "readable-text-v1");
