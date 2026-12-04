using System.Text.Json;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Packaging.Wire;

/// <summary>Frozen v1 wire names and enum strings. Domain changes must not silently change the archive contract.</summary>
internal static class V1Wire
{
    internal sealed record Blob(string Hash, long Length)
    {
        public PackageBlob Model() => new(Required(Hash), Length);
        public static Blob From(PackageBlob value) => new(value.Hash, value.Length);
    }
    internal sealed record Manifest(int FormatVersion, string PackageId, DateTimeOffset CreatedAt, Blob[] Records, Blob[] Blobs, string[]? RequiredFeatures = null)
    {
        public PackageManifest Model()
        {
            if (RequiredFeatures is { Length: > 0 }) throw new InvalidDataException("迁移包要求未支持的扩展功能。");
            return new(FormatVersion, Required(PackageId), CreatedAt,
                Required(Records).Select(b => Required(b).Model()).ToArray(), Required(Blobs).Select(b => Required(b).Model()).ToArray());
        }
        public static Manifest From(PackageManifest value) => new(value.FormatVersion, value.PackageId, value.CreatedAt,
            value.Records.Select(Blob.From).ToArray(), value.Blobs.Select(Blob.From).ToArray(), []);
    }
    internal sealed record Entry(string Id, string Kind, DateTimeOffset? Timestamp, string Label, string Text, int SourceLine)
    {
        public RecordEntry Model() => new(Required(Id), Kind switch {
            "user" => RecordEntryKind.User, "assistant" => RecordEntryKind.Assistant, "tool" => RecordEntryKind.Tool,
            "compaction" => RecordEntryKind.Compaction, "reasoning" => RecordEntryKind.Reasoning,
            _ => throw new InvalidDataException("不支持的 v1 消息类型。") }, Timestamp, Required(Label), Required(Text), SourceLine);
        public static Entry From(RecordEntry value) => new(value.Id, value.Kind.ToString().ToLowerInvariant(), value.Timestamp, value.Label, value.Text, value.SourceLine);
    }
    internal sealed record Asset(string OriginalPath, string? SourcePath, string Name, string Kind, string Status, Blob? Blob)
    {
        public PackedAsset Model() => new(Required(OriginalPath), SourcePath, Required(Name), Kind switch {
            "attachment" => FileReferenceKind.Attachment, "changedFile" => FileReferenceKind.ChangedFile,
            "messageLink" => FileReferenceKind.MessageLink, _ => throw new InvalidDataException("不支持的 v1 文件类型。") },
            Required(Status), Blob?.Model());
        public static Asset From(PackedAsset value) => new(value.OriginalPath, value.SourcePath, value.Name,
            value.Kind switch { FileReferenceKind.Attachment => "attachment", FileReferenceKind.ChangedFile => "changedFile", _ => "messageLink" },
            value.Status, value.Blob is null ? null : V1Wire.Blob.From(value.Blob));
    }
    internal sealed record Source(string Name, Blob Blob)
    {
        public PackedSource Model() => new(Required(Name), Required(Blob).Model());
        public static Source From(PackedSource value) => new(value.Name, V1Wire.Blob.From(value.Blob));
    }
    internal sealed record Notice(string Code, string Message, string? Source)
    {
        public ReadNotice Model() => new(Required(Code), Required(Message), Source);
        public static Notice From(ReadNotice value) => new(value.Code, value.Message, value.Source);
    }
    internal sealed record Record(string Key, string AgentId, string NativeId, string Title, string OriginalWorkspace,
        string ProducerVersion, DateTimeOffset? CreatedAt, DateTimeOffset UpdatedAt, Entry[] Entries,
        Asset[] Assets, Source[] Sources, Notice[] Notices)
    {
        public PackedRecord Model() => new(Required(Key), Required(AgentId), Required(NativeId), Required(Title),
            Required(OriginalWorkspace), Required(ProducerVersion), CreatedAt, UpdatedAt,
            Required(Entries).Select(v => Required(v).Model()).ToArray(), Required(Assets).Select(v => Required(v).Model()).ToArray(),
            Required(Sources).Select(v => Required(v).Model()).ToArray(), Required(Notices).Select(v => Required(v).Model()).ToArray());
        public static Record From(PackedRecord value) => new(value.Key, value.AgentId, value.NativeId, value.Title,
            value.OriginalWorkspace, value.ProducerVersion, value.CreatedAt, value.UpdatedAt,
            value.Entries.Select(Entry.From).ToArray(), value.Assets.Select(Asset.From).ToArray(),
            value.Sources.Select(Source.From).ToArray(), value.Notices.Select(Notice.From).ToArray());
    }
    private static T Required<T>(T? value) where T : class => value ?? throw new InvalidDataException("迁移包缺少必需字段。");
}
