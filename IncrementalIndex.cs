namespace AntiFragmentation;

// One instance per authorization partition and analyzer generation.
// Acquire an immutable read view before a batch of searches.
public sealed class IncrementalIndex(string partition, long generation)
{
    private readonly object gate = new();
    private readonly Dictionary<string,long> revisions = new();
    private readonly Dictionary<string,Prepared> documents = new();
    private readonly Dictionary<Term,Dictionary<string,Posting>> postings = new();
    public string Partition { get; } = partition;
    public long Generation { get; } = generation;

    private static IEnumerable<Term> Keys(Prepared doc) => doc.Title.Keys.Union(doc.Body.Keys)
        .Union(doc.Artifacts.Select(x => new Term(Channel.Identifier,x)));

    public bool Apply(VersionedItem row)
    {
        string id = row.Value.Id;
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var next = row.Visible && !row.Deleted ? TextFeatures.Extract(row.Value,row.Identifiers) : null;
        lock (gate)
        {
            if (revisions.TryGetValue(id,out long rev) && row.Revision <= rev) return false;
            if (documents.Remove(id,out var old))
                foreach (var key in Keys(old))
                {
                    postings[key].Remove(id);
                    if (postings[key].Count == 0) postings.Remove(key);
                }
            revisions[id] = row.Revision;
            if (next is null) return true;
            documents.Add(id,next);
            int tl = next.Tokens.Count(x => x.Field == "title");
            foreach (var key in Keys(next))
            {
                if (!postings.TryGetValue(key,out var docs)) postings[key] = docs = new();
                docs[id] = new(id,row.Revision,row.Value.Created,next.Title.GetValueOrDefault(key),
                    next.Body.GetValueOrDefault(key),tl,next.Tokens.Length-tl);
            }
            return true;
        }
    }

    public IndexView Freeze(DateTimeOffset asOf)
    {
        lock (gate)
        {
            var visible = documents.Where(p => p.Value.Value.Created <= asOf)
                .ToDictionary(p => p.Key,p => new VersionedItem(p.Value.Value,revisions[p.Key],true,
                    Identifiers:Array.AsReadOnly(p.Value.Artifacts)));
            return new(asOf,visible,postings);
        }
    }
}

public sealed class IndexView : IRetrievalIndex
{
    private readonly Dictionary<Term,Posting[]> lists = new();
    private readonly Dictionary<string,Seed> seeds = new();
    public IReadOnlyDictionary<string,VersionedItem> Items { get; }
    public DateTimeOffset AsOf { get; }
    public int Count => Items.Count;
    public FieldStats Titles { get; }
    public FieldStats Bodies { get; }
    internal IndexView(DateTimeOffset now, Dictionary<string,VersionedItem> items,
        Dictionary<Term,Dictionary<string,Posting>> postings)
    {
        AsOf = now;
        Items = items.AsReadOnly();
        var terms = items.Keys.ToDictionary(id => id,_ => new List<QueryTerm>());
        var lengths = new Dictionary<string,(int Title,int Body)>();
        foreach (var (key,docs) in postings)
        {
            var rows = docs.Values.Where(p => items.ContainsKey(p.Id)).OrderBy(p => p.Created)
                .ThenBy(p => p.Id,StringComparer.Ordinal).ToArray();
            if (rows.Length == 0) continue;
            lists.Add(key,rows);
            var term = new QueryTerm(key,rows.Length,rows.Count(p => p.TitleTf>0),rows.Count(p => p.BodyTf>0));
            foreach (var p in rows)
            {
                terms[p.Id].Add(term);
                lengths[p.Id] = (p.TitleLength,p.BodyLength);
            }
        }
        static FieldStats Stats(IEnumerable<int> values)
        {
            var nonempty = values.Where(x => x>0).ToArray();
            return new(nonempty.Length,nonempty.DefaultIfEmpty().Average());
        }
        Titles = Stats(lengths.Values.Select(x => x.Title));
        Bodies = Stats(lengths.Values.Select(x => x.Body));
        foreach (var (id,row) in items)
            seeds[id] = new(id,row.Revision,row.Value.Created,terms[id].AsReadOnly());
    }

    public Seed? GetSeed(string id) => seeds.GetValueOrDefault(id);
    public IEnumerable<PostingPage> Read(Seed seed,IReadOnlyList<QueryTerm> terms,TimeRange window,
        int cap,CancellationToken cancellation)
    {
        foreach (var t in terms)
        {
            cancellation.ThrowIfCancellationRequested();
            var rows = lists[t.Key];
            int lo = 0, hi = rows.Length;
            while (lo < hi)
            {
                int mid = lo + (hi-lo)/2;
                if (rows[mid].Created < window.Start) lo = mid+1;
                else hi = mid;
            }
            var page = new List<Posting>();
            bool more = false;
            for (int i=lo;i<rows.Length && rows[i].Created<=window.End;i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (rows[i].Id == seed.Id) continue;
                if (page.Count == cap) { more = true; break; }
                page.Add(rows[i]);
            }
            yield return new(t,page,more);
        }
    }
}
