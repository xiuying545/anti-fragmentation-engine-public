using System.Text.Json;

namespace AntiFragmentation;

internal static class ChainReview
{
    // Keep indirect evidence separate. Never use vocabulary or a shared artifact alone.
    internal static Finding[] Build(IndexView view, Graph graph, Finding[] strict,
        ILookup<string,Hypothesis> intents, IReadOnlyDictionary<string,Context> facts,
        ReviewPolicy? policy, CancellationToken ct)
    {
        var adjacent=graph.Edges.Where(e=>e.Relation is Relation.Dependency or Relation.Complementary)
            .SelectMany(e=>new[]{(e.A,e.B),(e.B,e.A)}).ToLookup(p=>p.Item1,p=>p.Item2);
        var pairs=graph.Edges.ToDictionary(e=>(e.A,e.B));
        var existing=strict.Select(f=>JsonSerializer.Serialize(f.Proposal.Members)).ToHashSet();
        var limited=(graph.LimitedIds??[]).ToHashSet(StringComparer.Ordinal);
        var visited=new HashSet<string>(StringComparer.Ordinal);
        var result=new List<Finding>();
        foreach (var seed in adjacent)
        {
            if (!visited.Add(seed.Key)) continue;
            var ids=new List<string>{seed.Key};
            for (int i=0;i<ids.Count;i++)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var next in adjacent[ids[i]])
                    if (visited.Add(next)) ids.Add(next);
            }
            // Do not make arbitrary slices of large components.
            if (ids.Count is <3 or >20) continue;
            ids.Sort(StringComparer.Ordinal);
            var members=ids.ToArray();
            if (existing.Contains(JsonSerializer.Serialize(members))) continue;
            var dates=ids.Select(id=>view.Items[id].Value.Created).ToArray();
            if (dates.Max()-dates.Min()>TimeSpan.FromDays(policy?.LinkedDays ?? 90)) continue;
            var evidence=new List<Edge>();
            for (int i=0;i<ids.Count;i++)
                for (int j=i+1;j<ids.Count;j++)
                    if (pairs.TryGetValue((ids[i],ids[j]),out var edge)) evidence.Add(edge);
            if (evidence.Any(e=>e.Relation is Relation.Unrelated or Relation.Duplicate)) continue;
            var key=Proposals.CaseKey(members);
            var proposal=new Proposal(key,"chain",members,evidence.ToArray(),ids.Any(limited.Contains));
            result.Add(Proposals.Check(view,proposal,ids.SelectMany(id=>intents[id]),facts,policy));
        }
        return result.ToArray();
    }
}
