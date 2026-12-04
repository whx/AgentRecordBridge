using AgentRecordBridge.Domain.Records;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AgentRecordBridge.Desktop.Features.Records;

public sealed class EntryViewModel(RecordEntry entry) : ObservableObject
{
    private bool _isExpanded;
    public bool IsCollapsible => entry.Kind is RecordEntryKind.Tool or RecordEntryKind.Reasoning;
    public bool IsMessage => !IsCollapsible;
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public string Heading => entry.Label + (entry.Timestamp is { } time ? "  ·  " + time.ToLocalTime().ToString("MM-dd HH:mm:ss") : "");
    public string Text => entry.Text;
    public string Summary
    {
        get
        {
            if (entry.Kind == RecordEntryKind.Reasoning) return "点击展开思考摘要";
            var text = entry.Text.AsSpan().Trim();
            var end = text.IndexOfAny('\r', '\n');
            if (end >= 0) text = text[..end];
            return text.Length > 160 ? text[..160].ToString() + "…" : text.ToString();
        }
    }
    public string KindText => entry.Kind switch
    {
        RecordEntryKind.User => "用户消息", RecordEntryKind.Assistant => "AI 回复",
        RecordEntryKind.Tool => "工具记录", RecordEntryKind.Reasoning => "思考摘要", _ => "上下文事件",
    };
}

public sealed class FileReferenceViewModel(FileReference file)
{
    public string Path => file.LocalPath ?? file.OriginalPath;
    public string KindText => file.Kind switch
    {
        FileReferenceKind.Attachment => "图片 / 附件", FileReferenceKind.ChangedFile => "变更文件", _ => "消息中的文件链接",
    };
    public string StatusText => file.Availability switch
    {
        FileAvailability.Present => "当前文件存在 · 历史内容未验证",
        FileAvailability.Missing => "原路径下未找到文件",
        FileAvailability.Embedded => "内嵌在会话中 · 尚未提取",
        FileAvailability.Remote => "远程引用 · 未下载或访问",
        _ => "路径暂无法解析",
    };
}
