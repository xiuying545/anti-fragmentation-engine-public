namespace AntiFragmentation;

// Optional data already present in memory, scoped to a specific revision.
public sealed record EvidenceReply(string Id,long Revision,Context Facts,Link[]? Links=null);

internal static class InvestigationPass
{
    internal static (Dictionary<string,Context>,Link[]) Run(IndexView view,
        IReadOnlyDictionary<string,Context> known,IEnumerable<Link>? links,
        IReadOnlyList<EvidenceReply> replies,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var facts=new Dictionary<string,Context>(known,StringComparer.Ordinal);
        var edges=new HashSet<Link>(links??[]);
        foreach (var group in replies.Where(r=>view.Items.TryGetValue(r.Id,out var request) &&
            request.Revision==r.Revision).GroupBy(r=>r.Id))
        {
            ct.ThrowIfCancellationRequested();
            if (group.Count()!=1) continue;
            var reply=group.Single();
            var old=facts.GetValueOrDefault(reply.Id)??new();
            var add=reply.Facts;
            static string? Fill(string? current,string? value) =>
                string.IsNullOrWhiteSpace(current)?value:current;
            facts[reply.Id]=old with {
                Outcome=Fill(old.Outcome,add.Outcome),Origin=Fill(old.Origin,add.Origin),
                AcceptanceRef=Fill(old.AcceptanceRef,add.AcceptanceRef),
                Capability=Fill(old.Capability,add.Capability),
                IndependentDelivery=old.IndependentDelivery??add.IndependentDelivery,
                HasFunctionalDependency=old.HasFunctionalDependency??add.HasFunctionalDependency,
                ActualMd=old.ActualMd??add.ActualMd,
                EstimateMd=old.EstimateMd??add.EstimateMd,IsRollup=old.IsRollup || add.IsRollup,
                Parent=old.ParentChecked?old.Parent:Fill(old.Parent,add.Parent),
                ParentChecked=old.ParentChecked || add.ParentChecked
            };
            foreach (var link in reply.Links??[])
                if (link.From==reply.Id && link.From!=link.To && view.Items.ContainsKey(link.To))
                    edges.Add(link);
        }
        return (facts,edges.ToArray());
    }
}
