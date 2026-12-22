using System.Text;
using System.Text.RegularExpressions;

namespace AntiFragmentation;

public sealed record TokenSpan(string Field, int Offset, int Length, string Normalized);
public sealed record Prepared(Item Value, TokenSpan[] Tokens, Dictionary<Term,int> Title,
    Dictionary<Term,int> Body, string[] Artifacts, string[] Warnings);

public static class TextFeatures
{
    // Example masks only. Apply a trusted source-specific sanitizer before ingestion.
    private static readonly Regex Secrets = new(
        @"(?i)\b(?:password|token|api[_-]?key|authorization)\s*[:=]\s*[^\r\n]+|[\w.+-]+@[\w.-]+",
        RegexOptions.NonBacktracking);
    private static readonly Regex Artifacts = new(
        @"\b[A-Z]{2,12}-[0-9]{1,12}\b|/[a-zA-Z0-9_-]+(?:/[a-zA-Z0-9_-]+)+",
        RegexOptions.NonBacktracking);
    private static readonly Regex Parts = new(@"[\p{L}\p{N}\p{M}]+|[.!?。！？\n\r]",
        RegexOptions.NonBacktracking);

    public static Prepared Extract(Item source, IEnumerable<string>? identifiers = null)
    {
        var spans = new List<TokenSpan>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in (identifiers ?? []).Append(source.Anchor))
            if (!string.IsNullOrWhiteSpace(id) && !Secrets.IsMatch(id)) ids.Add(id.Trim());

        string Clean(string value)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string clean = Secrets.Replace(value, m => new string(' ', m.Length));
            return Regex.Replace(clean, @"[^\r\n]+", m =>
                seen.Add(m.Value.Trim()) ? m.Value : new string(' ', m.Length));
        }

        Dictionary<Term,int> Parse(string field, string value)
        {
            var counts = new Dictionary<Term,int>();
            void Add(Term key) => counts[key] = counts.GetValueOrDefault(key) + 1;
            foreach (System.Text.RegularExpressions.Match m in Artifacts.Matches(value)) ids.Add(m.Value);
            string? a = null, b = null;
            foreach (System.Text.RegularExpressions.Match m in Parts.Matches(value))
            {
                if (".!?。！？\n\r".Contains(m.Value)) { a = b = null; continue; }
                var word = m.Value.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
                spans.Add(new(field,m.Index,m.Length,word));
                Add(new(Channel.Word,word));
                if (b != null) Add(new(Channel.Phrase,$"{b} {word}"));
                if (a != null) Add(new(Channel.Phrase,$"{a} {b} {word}"));
                a = b;
                b = word;
            }
            return counts;
        }
        var item = source with { Title = Clean(source.Title), Body = Clean(source.Body ?? ""),
            Anchor = null, Concept = null };
        var title = Parse("title",item.Title);
        var body = Parse("body",item.Body);
        return new(item, spans.ToArray(), title, body, ids.Order(StringComparer.Ordinal).ToArray(),
            spans.Count switch { 0 => ["Empty"], < 3 => ["Sparse"], _ => [] });
    }
}
