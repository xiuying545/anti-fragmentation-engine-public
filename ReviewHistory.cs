namespace AntiFragmentation;

public sealed record CaseMatch(string Decision,DateTimeOffset At,string[] Similarities,string[] Differences);

// No historical text, member IDs, actors or rationale leave this snapshot.
public sealed class ReviewHistory
{
    private readonly ILookup<string,Review> byCapability;
    internal ReviewHistory(Review[] rows) => byCapability=rows
        .Where(r=>Capability(r.Evidence)!=null)
        .OrderByDescending(r=>r.Decision!.At).ThenBy(r=>r.Key,StringComparer.Ordinal)
        .ToLookup(r=>Capability(r.Evidence)!);

    private static string? Capability(Finding f)
    {
        var keys=f.Members.Select(m=>Relationships.Canon(m.Context?.Capability)).Distinct().ToArray();
        return keys.Length==1 && keys[0].Length>0 ? keys[0] : null;
    }

    internal CaseMatch[] Match(Finding current,DateTimeOffset asOf)
    {
        if (Capability(current) is not string key) return [];
        var seen=current.Proposal.Members.ToHashSet(StringComparer.Ordinal);
        var results=new List<CaseMatch>();
        foreach (var row in byCapability[key])
        {
            var past=row.Evidence;
            if (row.Created>asOf || row.Decision!.At>asOf || past.Proposal.Members.Any(seen.Contains)) continue;
            var same=new List<string>{"Capability"};
            var different=new List<string>();
            void Compare(string name,bool equal) => (equal?same:different).Add(name);
            Compare("Member count",past.Members.Length==current.Members.Length);
            Compare("Dependency pattern",past.Proposal.Edges.Any(e=>e.Relation==Relation.Dependency)==
                current.Proposal.Edges.Any(e=>e.Relation==Relation.Dependency));
            if (past.Brief?.Effort.ThresholdMd is decimal threshold && threshold==current.Brief?.Effort.ThresholdMd &&
                past.Brief.Effort.Status!="Unknown" && current.Brief.Effort.Status!="Unknown")
                Compare("Effort band",past.Brief.Effort.Status==current.Brief.Effort.Status);
            if (same.Count<3) continue;
            seen.UnionWith(past.Proposal.Members);
            results.Add(new(row.Decision.Action.ToString(),row.Decision.At,same.ToArray(),different.ToArray()));
            if (results.Count==5) break;
        }
        return results.ToArray();
    }
}
