using System.Text;
using System.Text.RegularExpressions;

namespace ZapretControl.Core.Services;

public enum MarkdownBlockKind { Heading1, Heading2, Heading3, Paragraph, Bullet, Numbered, Quote }

public sealed class MarkdownInline
{
    public string Text { get; set; } = "";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Code { get; set; }
    public string LinkUrl { get; set; } = "";
}

public sealed class MarkdownBlock
{
    public MarkdownBlockKind Kind { get; set; }
    public string Number { get; set; } = "";
    public List<MarkdownInline> Inlines { get; set; } = new();
    public string PlainText => string.Concat(Inlines.Select(i => i.Text));
}

/// <summary>
/// Small dependency-free Markdown reader for signed release notes. It intentionally supports only
/// the safe formatting used by the project's release notes: headings, lists, quotes, bold/italic,
/// inline code and http(s) links. Raw HTML is shown as text and never rendered as markup.
/// </summary>
public static class ReleaseNotesMarkdown
{
    private static readonly Regex Ordered = new(@"^(\d{1,3})[.)]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex Link = new(@"^\[([^\]]+)\]\((https?://[^\s)]+)\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static List<MarkdownBlock> Parse(string? markdown)
    {
        var result = new List<MarkdownBlock>();
        if (string.IsNullOrWhiteSpace(markdown)) return result;
        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        StringBuilder? paragraph = null;
        var inFence = false;
        var code = new List<string>();

        void FlushParagraph()
        {
            if (paragraph is null) return;
            string text = paragraph.ToString().Trim();
            paragraph = null;
            if (text.Length == 0) return;
            result.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Paragraph, Inlines = ParseInline(text) });
        }

        foreach (string raw in lines)
        {
            string line = raw.TrimEnd();
            string trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (inFence)
                {
                    inFence = false;
                    if (code.Count > 0) result.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Paragraph, Inlines = new() { new MarkdownInline { Text = string.Join("\n", code), Code = true } } });
                    code.Clear();
                }
                else { FlushParagraph(); inFence = true; code.Clear(); }
                continue;
            }
            if (inFence) { code.Add(line); continue; }
            if (trimmed.Length == 0) { FlushParagraph(); continue; }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal)) { FlushParagraph(); AddHeading(3, trimmed[4..]); continue; }
            if (trimmed.StartsWith("## ", StringComparison.Ordinal)) { FlushParagraph(); AddHeading(2, trimmed[3..]); continue; }
            if (trimmed.StartsWith("# ", StringComparison.Ordinal)) { FlushParagraph(); AddHeading(1, trimmed[2..]); continue; }
            if (trimmed is "---" or "***" or "___") { FlushParagraph(); continue; }
            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
            {
                FlushParagraph();
                string quote = trimmed.Length > 1 ? trimmed[2..].TrimStart() : "";
                if (quote.Length > 0) result.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Quote, Inlines = ParseInline(quote) });
                continue;
            }
            string? bullet = null;
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal) || trimmed.StartsWith("• ", StringComparison.Ordinal))
                bullet = trimmed[2..].TrimStart();
            if (bullet is not null)
            {
                FlushParagraph();
                result.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Bullet, Inlines = ParseInline(bullet) });
                continue;
            }
            var ordered = Ordered.Match(trimmed);
            if (ordered.Success)
            {
                FlushParagraph();
                result.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Numbered, Number = ordered.Groups[1].Value, Inlines = ParseInline(ordered.Groups[2].Value) });
                continue;
            }
            paragraph ??= new StringBuilder();
            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(trimmed);
        }
        if (inFence && code.Count > 0) result.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Paragraph, Inlines = new() { new MarkdownInline { Text = string.Join("\n", code), Code = true } } });
        FlushParagraph();
        return result;

        void AddHeading(int level, string text)
        {
            // Release notes often use "## Heading ##"; strip optional closing hashes.
            string clean = text.Trim().TrimEnd('#').Trim();
            result.Add(new MarkdownBlock { Kind = level == 1 ? MarkdownBlockKind.Heading1 : level == 2 ? MarkdownBlockKind.Heading2 : MarkdownBlockKind.Heading3, Inlines = ParseInline(clean) });
        }
    }

    public static List<MarkdownInline> ParseInline(string text)
    {
        var list = new List<MarkdownInline>();
        var plain = new StringBuilder();
        void Flush() { if (plain.Length > 0) { list.Add(new MarkdownInline { Text = plain.ToString() }); plain.Clear(); } }
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > i + 1) { Flush(); list.Add(new MarkdownInline { Text = text[(i + 1)..end], Code = true }); i = end + 1; continue; }
            }
            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    foreach (var part in ParseInline(text[(i + 2)..end])) { part.Bold = true; list.Add(part); }
                    i = end + 2; continue;
                }
            }
            if (text[i] == '[')
            {
                var m = Link.Match(text[i..]);
                if (m.Success)
                {
                    Flush();
                    list.Add(new MarkdownInline { Text = m.Groups[1].Value, LinkUrl = m.Groups[2].Value, Bold = false });
                    i += m.Length; continue;
                }
            }
            if (text[i] == '*' && (i == 0 || char.IsWhiteSpace(text[i - 1])))
            {
                int end = text.IndexOf('*', i + 1);
                if (end > i + 1 && !char.IsWhiteSpace(text[end - 1]))
                {
                    Flush();
                    foreach (var part in ParseInline(text[(i + 1)..end])) { part.Italic = true; list.Add(part); }
                    i = end + 1; continue;
                }
            }
            plain.Append(text[i]); i++;
        }
        Flush();
        return list;
    }
}
