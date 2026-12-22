namespace AntiFragmentation;

public enum Relation { Duplicate, Complementary, Dependency, Similar, Uncertain, Unrelated }
public sealed record Link(string From,string To,bool Contradiction = false);
public sealed record Edge(string A,string B,Relation Relation,string[] Signals)
{
    public string[] DependsOnFrom { get; init; } = [];
    public string? Deferred { get; init; }
    public PairVerdict? Verdict { get; init; }
}
public sealed record Graph(Edge[] Edges,bool Partial)
{
    public string[]? LimitedIds { get; init; }
}
public static class Relationships
{
    public static string Canon(string? s) => (s ?? "").Trim().ToLowerInvariant();
    internal static (string,string) Pair(string a,string b) => string.CompareOrdinal(a,b)<0 ? (a,b) : (b,a);

    public static Graph Merge(IndexView view, IEnumerable<Hypothesis> intents,
        IEnumerable<Link>? links = null, int neighborLimit = 50, CancellationToken ct = default,
        IReadOnlyDictionary<string,Context>? context=null, ReviewPolicy? policy=null)
    {
        policy ??= new();
        policy.Validate();
        if (neighborLimit < 1) throw new ArgumentOutOfRangeException(nameof(neighborLimit));
        var signals = new Dictionary<(string,string),SortedSet<string>>();
        var limited = new HashSet<string>(StringComparer.Ordinal);
        var directions = new Dictionary<(string,string),SortedSet<string>>();
        void Add(string a,string b,string signal)
        {
            if (a == b || !view.Items.ContainsKey(a) || !view.Items.ContainsKey(b)) return;
            var key = Pair(a,b);
            if (!signals.TryGetValue(key,out var set)) signals[key] = set = new(StringComparer.Ordinal);
            set.Add(signal);
        }
        var reader = new CandidateReader(view);
        foreach (var id in view.Items.Keys)
        {
            var result = reader.Find(id,ct)!;
            if (result.Truncated) limited.Add(id);
            foreach (var match in result.Hits)
            foreach (var evidence in match.Evidence)
            foreach (var key in evidence.Keys)
                Add(id,match.Id,evidence.Channel == Channel.Identifier ? "artifact/"+key : "text/"+key);
        }
        foreach (var link in links ?? [])
        {
            if (!view.Items.ContainsKey(link.From) || !view.Items.ContainsKey(link.To)) continue;
            Add(link.From,link.To,link.Contradiction ? "conflict" : "dependency");
            if (link.Contradiction) continue;
            var pair = Pair(link.From,link.To);
            if (!directions.TryGetValue(pair,out var from)) directions[pair]=from=new(StringComparer.Ordinal);
            from.Add(link.From);
        }
        var hints = new HashSet<(string Id,string Key)>();
        var contributions = new Dictionary<(string,string),HashSet<(string,string)>>();
        foreach (var h in intents)
        {
            if (h.Uncertain || !view.Items.TryGetValue(h.Id,out var row) || row.Revision != h.Revision ||
                string.IsNullOrWhiteSpace(h.Outcome) || string.IsNullOrWhiteSpace(h.Action) ||
                string.IsNullOrWhiteSpace(h.Object)) continue;
            var key = (h.Id,"outcome/"+Canon(h.Outcome));
            if (!contributions.TryGetValue(key,out var parts)) contributions[key] = parts = new();
            parts.Add((Canon(h.Action),Canon(h.Object)));
            hints.Add((h.Id,key.Item2));
            hints.Add((h.Id,"object/"+Canon(h.Object)));
            // A quoted user goal can bridge distinct technical outcomes.
            // It only schedules a comparison and never proves a relationship.
            if (h.Goal?.Trim() is {Length: >=8 and <=160} goal &&
                h.Quote.Contains(goal,StringComparison.OrdinalIgnoreCase))
                hints.Add((h.Id,"goal/"+Canon(goal)));
            foreach (var alias in h.Aliases ?? [])
                hints.Add((h.Id,"outcome/"+Canon(alias)));
        }
        // Acceptance reference + shared outcome can connect different technical descriptions.
        // Never use a shared team, release, estimate or capability alone.
        if (context!=null)
        foreach (var id in view.Items.Keys)
        {
            if (!context.TryGetValue(id,out var fact)) continue;
            string origin=fact.AcceptanceRef?.Trim() ?? "", outcome=Canon(fact.Outcome);
            if (!string.IsNullOrWhiteSpace(fact.Origin)) hints.Add((id,"origin/"+fact.Origin.Trim()));
            if (outcome.Length>0) hints.Add((id,"recorded/"+outcome));
            if (origin.Length>0 && outcome.Length>0)
                hints.Add((id,"scope/"+System.Text.Json.JsonSerializer.Serialize(new[]{origin,outcome})));
        }
        foreach (var bucket in hints.GroupBy(k => k.Key))
        {
            bool scope=bucket.Key.StartsWith("scope/",StringComparison.Ordinal);
            bool recorded=bucket.Key.StartsWith("recorded/",StringComparison.Ordinal);
            scope |= bucket.Key.StartsWith("origin/",StringComparison.Ordinal);
            int days=scope ? policy.LinkedDays : recorded || bucket.Key.StartsWith("outcome/",StringComparison.Ordinal)
                ? policy.OutcomeDays : Math.Min(7,policy.OutcomeDays);
            var ids = bucket.Select(k => k.Item1).OrderBy(id => view.Items[id].Value.Created)
                .ThenBy(id => id,StringComparer.Ordinal).ToArray();
            for (int i=0;i<ids.Length;i++)
            {
                ct.ThrowIfCancellationRequested();
                for (int j=i+1;j<ids.Length;j++)
                {
                    if (view.Items[ids[j]].Value.Created-view.Items[ids[i]].Value.Created > TimeSpan.FromDays(days)) break;
                    if (j-i>neighborLimit) { limited.Add(ids[i]); break; }
                    bool exact = contributions.ContainsKey((ids[i],bucket.Key)) &&
                        contributions.ContainsKey((ids[j],bucket.Key));
                    Add(ids[i],ids[j],scope || recorded || exact ? bucket.Key : "hint/"+bucket.Key);
                }
            }
        }
        Relation Classify(string a,string b,SortedSet<string> set)
        {
            if (set.Contains("conflict")) return Relation.Unrelated;
            if (set.Contains("dependency")) return Relation.Dependency;
            var first = view.Items[a].Value;
            var second = view.Items[b].Value;
            if (!string.IsNullOrWhiteSpace(first.Title) && Canon(first.Title)==Canon(second.Title)
                && Canon(first.Body)==Canon(second.Body)) return Relation.Duplicate;
            foreach (var key in set.Where(k => k.StartsWith("outcome/",StringComparison.Ordinal)))
                if (contributions[(a,key)].Any(x=>contributions[(b,key)].Any(y=>
                    x.Item1!=y.Item1 && x.Item2==y.Item2))) return Relation.Complementary;
            return set.Count > 1 ? Relation.Similar : Relation.Uncertain;
        }
        return new(signals.OrderBy(x => x.Key.Item1,StringComparer.Ordinal)
            .ThenBy(x => x.Key.Item2,StringComparer.Ordinal)
            .Select(x => new Edge(x.Key.Item1,x.Key.Item2,Classify(x.Key.Item1,x.Key.Item2,x.Value),
                x.Value.ToArray()) { DependsOnFrom = directions.TryGetValue(x.Key,out var from) ? from.ToArray() : [] })
            .ToArray(),limited.Count>0) { LimitedIds=limited.Order(StringComparer.Ordinal).ToArray() };
    }
}

public sealed record PairInput(string Id,long Revision,string Title,string Body,Hypothesis[] Intent);
public sealed record PairVerdict(string A,string B,string Relation,string QuoteA,string QuoteB,
    string Explanation,string? Outcome=null,string? DependsOnFrom=null,string? CounterEvidence=null);

public interface IPairModel
{
    bool SupportsPairs { get; }
    Task<PairVerdict> CompareAsync(PairInput a,PairInput b,CancellationToken ct);
}
