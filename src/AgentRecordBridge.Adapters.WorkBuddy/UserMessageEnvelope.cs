using System.Text.RegularExpressions;

namespace AgentRecordBridge.Adapters.WorkBuddy;

/// <summary>Recognize a complete producer envelope, never strip arbitrary XML from user text.</summary>
internal static class UserMessageEnvelope
{
    private static readonly Regex ReminderHeader = new(
        "\\A<system-reminder\\s+data-role\\s*=\\s*(?:\"(?:user-context|additional-data)\"|'(?:user-context|additional-data)')\\s*>\\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static string Project(string text)
    {
        var start = 0;
        SkipSeparators(text, ref start, escaped: false);
        var escaped = text.AsSpan(start).StartsWith("\\<system-reminder", StringComparison.Ordinal);
        var marker = escaped ? "\\" : "";
        var reminderOpen = marker + "<system-reminder";
        var reminderClose = marker + "</system-reminder>";
        var count = 0;
        while (text.AsSpan(start).StartsWith(reminderOpen, StringComparison.Ordinal))
        {
            var headerStart = start + marker.Length;
            var headerEnd = text.IndexOf('>', headerStart);
            // Producer headers are small; unknown attributes/layouts remain visible unchanged.
            if (headerEnd < 0 || headerEnd - headerStart > 256 ||
                !ReminderHeader.IsMatch(text.Substring(headerStart, headerEnd - headerStart + 1))) return text;
            var end = text.IndexOf(reminderClose, headerEnd + 1, StringComparison.Ordinal);
            if (end < 0) return text;
            start = end + reminderClose.Length;
            SkipSeparators(text, ref start, escaped);
            count++;
        }
        var queryOpen = marker + "<user_query>";
        var queryClose = marker + "</user_query>";
        if (count == 0 || !text.AsSpan(start).StartsWith(queryOpen, StringComparison.Ordinal)) return text;
        var queryStart = start + queryOpen.Length;
        // Use the final close: literal tags or code inside the question must remain intact.
        var queryEnd = text.LastIndexOf(queryClose, StringComparison.Ordinal);
        if (queryEnd < queryStart) return text;
        var tail = queryEnd + queryClose.Length;
        SkipSeparators(text, ref tail, escaped);
        if (tail != text.Length || string.IsNullOrWhiteSpace(text[queryStart..queryEnd])) return text;
        return text[queryStart..queryEnd];
    }

    private static void SkipSeparators(string text, ref int position, bool escaped)
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position])) { position++; continue; }
            // Escaped Markdown copies may end each wrapper line with a backslash.
            if (escaped && text[position] == '\\' && position + 1 < text.Length && char.IsWhiteSpace(text[position + 1]))
            { position++; continue; }
            break;
        }
    }
}
