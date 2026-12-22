using System.Text;
using System.Text.RegularExpressions;

namespace AntiFragmentation;

public enum Channel { Word, Phrase, Identifier }
public readonly record struct Term(Channel Kind, string Value);
public readonly record struct FieldStats(int Count, double Average);
public sealed record Posting(string Id, long Revision, DateTimeOffset Created,
    int TitleTf, int BodyTf, int TitleLength, int BodyLength);
public sealed record QueryTerm(Term Key, int Df, int TitleDf, int BodyDf);
public sealed record Seed(string Id, long Revision, DateTimeOffset Created,
    IReadOnlyList<QueryTerm> Terms);
public sealed record PostingPage(QueryTerm Term, IReadOnlyList<Posting> Rows, bool HasMore);

// Scoped to ONE authorized snapshot. Return only current, visible revisions.
// Exclude the seed before applying the per-term cap. Batch all terms in one read.
public interface IRetrievalIndex
{
    DateTimeOffset AsOf { get; }
    int Count { get; }
    FieldStats Titles { get; }
    FieldStats Bodies { get; }
    Seed? GetSeed(string id);
    IEnumerable<PostingPage> Read(Seed seed, IReadOnlyList<QueryTerm> terms,
        TimeRange window, int cap, CancellationToken cancellation);
}

public sealed record VersionedItem(Item Value, long Revision, bool Visible, bool Deleted = false,
    IReadOnlyList<string>? Identifiers = null);

// Example adapter for small snapshots. Reuse a persistent index for larger corpora.
public sealed class SnapshotIndex : IRetrievalIndex
{
    private readonly Dictionary<Term, List<Posting>> lists = new();
    private readonly Dictionary<string, Seed> seeds = new(StringComparer.Ordinal);
    public DateTimeOffset AsOf { get; }
    public int Count => seeds.Count;
    public FieldStats Titles { get; }
    public FieldStats Bodies { get; }

    private static (Dictionary<Term,int> Counts, int Length) Analyze(string text)
    {
        var counts = new Dictionary<Term,int>();
        int length = 0;
        void Add(Term key) => counts[key] = counts.GetValueOrDefault(key) + 1;
        foreach (string line in Regex.Split(text.Normalize(NormalizationForm.FormKC)
                     .ToLowerInvariant(), @"[.!?。！？\r\n]+"))
        {
            string? previous = null, older = null;
            foreach (System.Text.RegularExpressions.Match match in Regex.Matches(line, @"[\p{L}\p{N}]+"))
            {
                var word = match.Value;
                Add(new(Channel.Word, word));
                length++;
                if (previous != null) Add(new(Channel.Phrase, previous + " " + word));
                if (older != null) Add(new(Channel.Phrase, older + " " + previous + " " + word));
                older = previous;
                previous = word;
            }
        }
        return (counts, length);
    }

    public SnapshotIndex(IEnumerable<VersionedItem> snapshot, DateTimeOffset asOf)
    {
        AsOf = asOf.ToUniversalTime();
        int nt = 0, nb = 0;
        long lt = 0, lb = 0;
        var keys = new Dictionary<string,Term[]>();
        foreach (var group in snapshot.GroupBy(r => r.Value.Id, StringComparer.Ordinal))
        {
            var latest = group.Max(r => r.Revision);
            var revisions = group.Where(r => r.Revision == latest).ToArray();
            if (revisions.Any(r => r.Deleted || !r.Visible)) continue;
            var row = revisions[0];
            var x = row.Value;
            if (x.Created > AsOf) continue;
            ArgumentException.ThrowIfNullOrWhiteSpace(x.Id);
            var ids = (row.Identifiers ?? Array.Empty<string>()).ToArray();
            if (revisions.Any(r => r.Value != x ||
                !(r.Identifiers ?? Array.Empty<string>()).SequenceEqual(ids)))
                throw new ArgumentException("Conflicting latest revisions.");
            var (title, tl) = Analyze(x.Title);
            var (body, bl) = Analyze(x.Body);
            if (tl > 0) { nt++; lt += tl; }
            if (bl > 0) { nb++; lb += bl; }
            var artifacts = ids.Append(x.Anchor).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => new Term(Channel.Identifier, s!.Trim()));
            var terms = title.Keys.Union(body.Keys).Union(artifacts).ToArray();
            keys.Add(x.Id, terms);
            seeds.Add(x.Id, new(x.Id, latest, x.Created, Array.Empty<QueryTerm>()));
            foreach (var key in terms)
            {
                if (!lists.TryGetValue(key, out var list)) lists[key] = list = new();
                list.Add(new(x.Id, latest, x.Created, title.GetValueOrDefault(key),
                    body.GetValueOrDefault(key), tl, bl));
            }
        }
        Titles = new(nt, nt == 0 ? 0 : (double)lt / nt);
        Bodies = new(nb, nb == 0 ? 0 : (double)lb / nb);
        var stats = new Dictionary<Term, QueryTerm>();
        foreach (var (key, list) in lists)
        {
            list.Sort((a,b) => a.Created != b.Created ? a.Created.CompareTo(b.Created)
                : StringComparer.Ordinal.Compare(a.Id,b.Id));
            stats[key] = new(key, list.Count, list.Count(p => p.TitleTf > 0), list.Count(p => p.BodyTf > 0));
        }
        foreach (var (id, terms) in keys)
            seeds[id] = seeds[id] with { Terms = Array.AsReadOnly(terms.Select(k => stats[k]).ToArray()) };
    }

    public Seed? GetSeed(string id) => seeds.GetValueOrDefault(id);

    public IEnumerable<PostingPage> Read(Seed seed, IReadOnlyList<QueryTerm> terms,
        TimeRange window, int cap, CancellationToken cancellation)
    {
        foreach (var term in terms)
        {
            cancellation.ThrowIfCancellationRequested();
            var list = lists[term.Key];
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (list[mid].Created < window.Start) lo = mid + 1;
                else hi = mid;
            }
            var rows = new List<Posting>();
            bool more = false;
            for (int i = lo; i < list.Count && list[i].Created <= window.End; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (list[i].Id == seed.Id) continue;
                if (rows.Count == cap) { more = true; break; }
                rows.Add(list[i]);
            }
            yield return new(term, rows, more);
        }
    }
}
