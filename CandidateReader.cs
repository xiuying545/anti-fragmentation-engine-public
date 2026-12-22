namespace AntiFragmentation;

[Flags]
public enum CoverageLimit { None = 0, Terms = 1, Postings = 2, Channel = 4, Results = 8 }
public sealed record Evidence(Channel Channel, int Rank, double Score, string[] Keys, bool Extended);
public sealed record Candidate(string Id, long Revision, double Score, Evidence[] Evidence);
public sealed record RetrievalResult(string SeedId, long SeedRevision, Candidate[] Hits,
    CoverageLimit Limits, int RowsVisited)
{
    public bool Truncated => Limits != CoverageLimit.None;
}

public static class Ranking
{
    public static double Idf(int n, int df) =>
        df <= 0 || n < df ? 0 : Math.Log(1.0 + (n - df + 0.5) / (df + 0.5));

    public static double Bm25(FieldStats field, int df, int tf, int length)
    {
        if (tf <= 0 || length <= 0 || field.Average <= 0) return 0;
        return Idf(field.Count, df) * tf * 2.2 /
            (tf + 1.2 * (0.25 + 0.75 * length / field.Average));
    }

    public static double Reciprocal(int rank) => rank > 0 ? 1.0 / (60.0 + rank) : 0;
}

public sealed class CandidateReader
{
    private readonly IRetrievalIndex index;
    private readonly RetrievalOptions options;
    private sealed class Score
    {
        public double Value;
        public bool Extended;
        public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);
    }

    public CandidateReader(IRetrievalIndex index, RetrievalOptions? options = null)
    {
        this.index = index;
        this.options = options ?? new();
        this.options.Validate();
    }

    // Null deliberately hides the difference between inaccessible and missing seeds.
    public RetrievalResult? Find(string id, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var seed = index.GetSeed(id);
        if (seed is null) return null;
        var primary = WindowPlanner.Select(seed.Created, index.AsOf, options);
        var limits = CoverageLimit.None;
        int visited = 0;
        var fused = new Dictionary<string, List<Evidence>>(StringComparer.Ordinal);
        var revisions = new Dictionary<string,long>(StringComparer.Ordinal);
        foreach (var kind in Enum.GetValues<Channel>())
        {
            int cap = kind switch {
                Channel.Word => options.Words,
                Channel.Phrase => options.Phrases,
                _ => options.Identifiers
            };
            var terms = seed.Terms.Where(t => t.Key.Kind == kind && t.Df > 1)
                .DistinctBy(t => t.Key).OrderBy(t => t.Df)
                .ThenBy(t => t.Key.Value, StringComparer.Ordinal).Take(cap + 1).ToArray();
            if (terms.Length == 0) continue;
            if (terms.Length > cap) limits |= CoverageLimit.Terms;
            var window = kind == Channel.Identifier
                ? WindowPlanner.Select(seed.Created, index.AsOf, options, true) : primary;
            var scores = new Dictionary<string,Score>(StringComparer.Ordinal);
            foreach (var page in index.Read(seed, terms.Take(cap).ToArray(), window,
                         options.MaxPostings, cancellation))
            {
                if (page.HasMore || page.Rows.Count > options.MaxPostings) limits |= CoverageLimit.Postings;
                var q = page.Term;
                foreach (var p in page.Rows.Take(options.MaxPostings))
                {
                    cancellation.ThrowIfCancellationRequested();
                    visited++;
                    if (p.Id == id || p.Created < window.Start || p.Created > window.End) continue;
                    if (revisions.TryGetValue(p.Id, out var revision) && revision != p.Revision)
                        throw new InvalidOperationException("Mixed revisions. Retry with a fresh snapshot.");
                    revisions[p.Id] = p.Revision;
                    if (!scores.TryGetValue(p.Id, out var score)) scores[p.Id] = score = new();
                    if (!score.Keys.Add(q.Key.Value)) continue;
                    score.Extended |= p.Created < primary.Start || p.Created > primary.End;
                    score.Value += kind switch {
                        Channel.Word => 2.5 * Ranking.Bm25(index.Titles, q.TitleDf, p.TitleTf, p.TitleLength)
                            + Ranking.Bm25(index.Bodies, q.BodyDf, p.BodyTf, p.BodyLength),
                        Channel.Phrase => 1,
                        _ => Ranking.Idf(index.Count, q.Df)
                    };
                }
            }
            var top = scores.Where(p => p.Value.Value > 0)
                .OrderByDescending(p => p.Value.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
                .Take(options.ChannelLimit + 1).ToArray();
            if (top.Length > options.ChannelLimit) limits |= CoverageLimit.Channel;
            int rank = 0;
            foreach (var (key, score) in top.Take(options.ChannelLimit))
            {
                if (!fused.TryGetValue(key, out var evidence)) fused[key] = evidence = new();
                evidence.Add(new(kind, ++rank, score.Value, score.Keys.Order(StringComparer.Ordinal).ToArray(), score.Extended));
            }
        }
        if (fused.Count > options.ResultLimit) limits |= CoverageLimit.Results;
        var hits = fused.Select(p => new Candidate(p.Key, revisions[p.Key],
                p.Value.Sum(e => Ranking.Reciprocal(e.Rank)), p.Value.ToArray()))
            .OrderByDescending(c => c.Score).ThenBy(c => c.Id, StringComparer.Ordinal)
            .Take(options.ResultLimit).ToArray();
        return new(id, seed.Revision, hits, limits, visited);
    }
}
