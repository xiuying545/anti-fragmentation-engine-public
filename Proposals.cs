using System.Text.Json;

namespace AntiFragmentation;

public sealed record Proposal(string Key,string Signal,string[] Members,Edge[] Edges,bool Partial);
public sealed record Context(string? Parent = null,string? Incident = null,
    decimal? EstimateMd = null, bool IsRollup = false, string? Project = null,
    bool ParentChecked = false, bool? DeclaredRepair = null,
    string? Outcome=null, string? Origin=null, string? Capability=null,
    bool? IndependentDelivery=null, bool? HasFunctionalDependency=null, string? AcceptanceRef=null,
    decimal? ActualMd=null,string? DeclaredKind=null);
public sealed record MemberEvidence(string Id,long Revision,string Team,Hypothesis[] Quotes,Context? Context);
public sealed record Finding(Proposal Proposal,MemberEvidence[] Members,string Strength,
    string Completeness,string Priority,string[] Alternatives,string[] Missing,string? Weakest)
{
    public ReviewBrief? Brief { get; init; }
}

public static class Proposals
{
    // Scope this identity to one authorized store. Signals are versioned evidence.
    internal static string CaseKey(IEnumerable<string> members) =>
        JsonSerializer.Serialize(members.Order(StringComparer.Ordinal).ToArray());

    public static IEnumerable<Proposal> Expand(IndexView view,Graph graph,int maxMembers = 20,ReviewPolicy? policy=null)
    {
        policy ??= new();
        policy.Validate();
        if (maxMembers < 2) throw new ArgumentOutOfRangeException(nameof(maxMembers));
        var limited = graph.LimitedIds?.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>();
        var buckets = graph.Edges.Where(e => e.Relation != Relation.Unrelated)
            .SelectMany(e => e.Signals.Where(s => s.StartsWith("artifact/",StringComparison.Ordinal)
                || s.StartsWith("outcome/",StringComparison.Ordinal) || s.StartsWith("verified/",StringComparison.Ordinal) || s.StartsWith("scope/",StringComparison.Ordinal) || s=="dependency"
                || s.StartsWith("origin/",StringComparison.Ordinal) || s.StartsWith("recorded/",StringComparison.Ordinal))
                .Select(s => (Signal:s,Edge:e))).GroupBy(x => x.Signal);
        foreach (var bucket in buckets.OrderBy(b => b.Key,StringComparer.Ordinal))
        {
            int days=bucket.Key.StartsWith("origin/",StringComparison.Ordinal) || bucket.Key=="dependency" || bucket.Key.StartsWith("scope/",StringComparison.Ordinal)
                ? policy.LinkedDays : bucket.Key.StartsWith("artifact/",StringComparison.Ordinal)
                ? Math.Min(14,policy.LinkedDays) : policy.OutcomeDays;
            var edges = bucket.ToDictionary(x => (x.Edge.A,x.Edge.B),x => x.Edge);
            var neighbors = bucket.SelectMany(x => new[]{(x.Edge.A,x.Edge.B),(x.Edge.B,x.Edge.A)})
                .ToLookup(x => x.Item1,x => x.Item2);
            foreach (var seed in neighbors.OrderBy(g => g.Key,StringComparer.Ordinal))
            {
                var members = new List<string>{seed.Key};
                var evidence = new List<Edge>();
                bool partial = limited==null && graph.Partial;
                foreach (var id in seed.Order(StringComparer.Ordinal))
                {
                    if (members.Count==maxMembers) { partial=true; break; }
                    if (!members.All(m => edges.ContainsKey(Relationships.Pair(m,id)) &&
                        (view.Items[m].Value.Created-view.Items[id].Value.Created).Duration() <= TimeSpan.FromDays(days)))
                        continue;
                    evidence.AddRange(members.Select(m => edges[Relationships.Pair(m,id)]));
                    members.Add(id);
                }
                partial |= limited!=null && members.Any(limited.Contains);
                members.Sort(StringComparer.Ordinal);
                var key = JsonSerializer.Serialize(new { signal=bucket.Key,members });
                if (members.Count>1 && seen.Add(key))
                    yield return new(CaseKey(members),bucket.Key,members.ToArray(),evidence.OrderBy(e=>e.A,StringComparer.Ordinal)
                        .ThenBy(e=>e.B,StringComparer.Ordinal).ToArray(),partial);
            }
        }
    }

    public static Finding Check(IndexView view,Proposal proposal,IEnumerable<Hypothesis> intents,
        IReadOnlyDictionary<string,Context> context,ReviewPolicy? policy=null)
    {
        policy ??= new();
        policy.Validate();
        var byId = intents.ToLookup(h=>h.Id);
        var missing = new List<string>();
        var alternatives = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var edge in proposal.Edges)
            if (!string.IsNullOrWhiteSpace(edge.Verdict?.CounterEvidence))
                alternatives.Add(edge.Verdict.CounterEvidence);
        var members = new List<MemberEvidence>();
        foreach (var id in proposal.Members)
        {
            if (!view.Items.TryGetValue(id,out var row)) throw new UnauthorizedAccessException();
            var quotes = byId[id].Where(h => h.Revision==row.Revision && h.Field is "title" or "body" &&
                !string.IsNullOrWhiteSpace(h.Quote) &&
                (h.Field=="body" ? row.Value.Body : row.Value.Title).Contains(h.Quote,StringComparison.Ordinal))
                .OrderBy(h=>h.Field,StringComparer.Ordinal).ThenBy(h=>h.Offset).ToArray();
            if (!quotes.Any(h=>!h.Uncertain && (!proposal.Signal.StartsWith("outcome/",StringComparison.Ordinal)
                || "outcome/"+Relationships.Canon(h.Outcome)==proposal.Signal))) missing.Add("Contribution: "+id);
            if (!context.TryGetValue(id,out var facts)) missing.Add("Context: "+id);
            foreach (var h in quotes)
                if (!string.IsNullOrWhiteSpace(h.Alternative)) alternatives.Add(h.Alternative);
            members.Add(new(id,row.Revision,row.Value.Team,quotes,facts));
        }
        void Common(string label,IEnumerable<string?> values)
        {
            var unique = values.Distinct().ToArray();
            if (unique.Length==1 && !string.IsNullOrWhiteSpace(unique[0])) alternatives.Add(label+unique[0]);
        }
        Common("Shared incident: ",members.Select(m=>m.Context?.Incident));
        Common("Shared parent: ",members.Select(m=>m.Context?.Parent));
        if (proposal.Partial) missing.Add("Limited retrieval");
        bool strong = proposal.Edges.All(e=>e.Relation==Relation.Complementary);
        string priority = missing.Count>0 ? "Clarify" : alternatives.Count>0 || !strong ? "Inspect" : "Review first";
        return ReviewAssessment.Enrich(new(proposal,members.ToArray(),strong ? "Complementary" : "Possible",
            missing.Count==0 ? "Complete" : "Partial",priority,alternatives.ToArray(),missing.ToArray(),
            members.MinBy(m=>m.Quotes.Count(h=>!h.Uncertain))?.Id),view,policy);
    }
}
