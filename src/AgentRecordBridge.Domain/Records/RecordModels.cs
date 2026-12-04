namespace AgentRecordBridge.Domain.Records;

public sealed record RecordLocator(string AgentId, string SourceRoot, string RelativePath, string NativeId);

public sealed record RecordSummary(
    RecordLocator Locator,
    string Title,
    string WorkingDirectory,
    DateTimeOffset? CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsArchived,
    string ProducerVersion,
    long SourceBytes);

public sealed record ReadNotice(string Code, string Message, string? Source = null);

public sealed record RecordScanResult(
    IReadOnlyList<RecordSummary> Records,
    IReadOnlyList<ReadNotice> Notices,
    int FilesExamined);

public enum RecordEntryKind { User, Assistant, Tool, Compaction, Reasoning }

public sealed record RecordEntry(
    string Id,
    RecordEntryKind Kind,
    DateTimeOffset? Timestamp,
    string Label,
    string Text,
    int SourceLine);

public enum FileReferenceKind { Attachment, ChangedFile, MessageLink }
public enum FileAvailability { Present, Missing, Embedded, Remote, Unresolved }

/// <summary>A reference observed in history; presence never certifies historical file contents.</summary>
public sealed record FileReference(
    string OriginalPath,
    string? LocalPath,
    FileReferenceKind Kind,
    FileAvailability Availability,
    int SourceLine);

/// <summary>A bounded, display-only projection. It is not an export or a resumable session.</summary>
public sealed record RecordPreview(
    IReadOnlyList<RecordEntry> Entries,
    IReadOnlyList<FileReference> Files,
    IReadOnlyList<ReadNotice> Notices,
    long SnapshotBytes,
    bool IsPartial);
