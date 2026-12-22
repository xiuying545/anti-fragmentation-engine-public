using System.Text;
using System.Text.RegularExpressions;

namespace AntiFragmentation;

public record Item(string Id, string Team, DateTimeOffset Created, string Title,
    string Body = "", string? Anchor = null, string? Concept = null);

public record Match(string Id, double Rank, string[] Evidence);
public record Result(Match[] Hits, bool Truncated);

public sealed class Engine
{
    private readonly Dictionary<string, Item> items;
    private readonly Dictionary<string, string[]> features = new();
    private readonly Dictionary<string, List<string>> postings = new();

    // One instance per authorized snapshot. Anchor is a specific shared artifact.
    // Concept is an optional reviewed tag supplied by the caller.
    public Engine(IEnumerable<Item> snapshot)
    {
        items = snapshot.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var x in items.Values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(x.Id);
            features[x.Id] = Keys(x).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var key in features[x.Id])
            {
                if (!postings.TryGetValue(key, out var ids))
                    postings[key] = ids = new List<string>();
                ids.Add(x.Id);
            }
        }
    }

    private static IEnumerable<string> Keys(Item x)
    {
        var text = (x.Title + " " + x.Body).Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        foreach (System.Text.RegularExpressions.Match m in Regex.Matches(text, @"[\p{L}\p{N}]+"))
            if (m.Length >= 3) yield return "w/" + m.Value;
        if (!string.IsNullOrWhiteSpace(x.Anchor)) yield return "a/" + x.Anchor.Trim();
        if (!string.IsNullOrWhiteSpace(x.Concept)) yield return "c/" + x.Concept.Trim().ToLowerInvariant();
    }

    public Result Find(string seed, int days = 7, int limit = 15, int maxPosting = 500)
    {
        if (days < 1 || days > 365 || limit < 1 || limit == int.MaxValue || maxPosting < 1)
            throw new ArgumentOutOfRangeException();
        var origin = items[seed];
        var overlap = new Dictionary<string, List<string>>();
        bool partialScan = false;
        foreach (var key in features[seed])
        {
            var ids = postings[key];
            if (ids.Count > maxPosting) { partialScan = true; continue; }
            foreach (var id in ids)
            {
                if (id == seed || (items[id].Created - origin.Created).Duration() > TimeSpan.FromDays(days))
                    continue;
                if (!overlap.TryGetValue(id, out var list))
                    overlap[id] = list = new List<string>();
                list.Add(key);
            }
        }
        double Weight(string key) => key.StartsWith("a/", StringComparison.Ordinal) ? 6 :
            key.StartsWith("c/", StringComparison.Ordinal) ? 4 :
            Math.Log((items.Count + 1.0) / (postings[key].Count + 0.5));
        var ranked = overlap.Where(p => p.Value.Count >= 2 || p.Value.Any(k => k[0] != 'w'))
            .Select(p => new Match(p.Key, p.Value.Sum(Weight), p.Value.Order(StringComparer.Ordinal).ToArray()))
            .OrderByDescending(m => m.Rank).ThenBy(m => m.Id, StringComparer.Ordinal)
            .Take(limit + 1).ToArray();
        return new Result(ranked.Take(limit).ToArray(), partialScan || ranked.Length > limit);
    }

    // Greedy complete-link proposal. Every admitted pair must share the same
    // non-lexical key with the entire group and fit the time span.
    public string[] Propose(string seed, int days = 7)
    {
        var group = new List<string> { seed };
        var common = features[seed].Where(k => k[0] != 'w').ToHashSet();
        foreach (var hit in Find(seed, days).Hits)
        {
            if (!common.Overlaps(hit.Evidence)) continue;
            if (group.Any(id => (items[id].Created - items[hit.Id].Created).Duration()
                > TimeSpan.FromDays(days))) continue;
            common.IntersectWith(hit.Evidence);
            group.Add(hit.Id);
        }
        return group.Count > 1 ? group.ToArray() : Array.Empty<string>();
    }
}
