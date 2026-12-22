namespace AntiFragmentation;

internal static class ScopeChecks
{
    // Opposite state transitions can also represent a valid toggle. Ask for the conditions.
    private static readonly (string Left,string Right)[] opposites =
    [
        ("enable","disable"), ("allow","deny"), ("activate","deactivate"),
        ("add","remove"), ("include","exclude"), ("grant","revoke"),
        ("open","close"), ("approve","reject"), ("start","stop"),
        ("启用","禁用"), ("开启","关闭"), ("允许","禁止")
    ];

    internal static bool Opposed(IEnumerable<Contribution> contributions)
    {
        foreach (var group in contributions.GroupBy(c=>Relationships.Canon(c.Object)))
        {
            var actions=group.ToLookup(c=>Relationships.Canon(c.Action));
            foreach (var (left,right) in opposites)
                if (actions[left].Any(a=>actions[right].Any(b=>a.Id!=b.Id))) return true;
        }
        return false;
    }

    internal static void Evaluate(MemberEvidence[] members,List<Contribution> contributions,
        string? proposedOutcome,EffortSummary effort,List<string> patterns,List<string> questions,
        List<string> missing,SortedSet<string> alternatives)
    {
        if (proposedOutcome!=null && members.Any(m=>
            !string.IsNullOrWhiteSpace(m.Context?.Outcome) &&
            Relationships.Canon(m.Context.Outcome)!=Relationships.Canon(proposedOutcome)))
        {
            patterns.Add("Outcome needs reconciliation");
            missing.Add("Reconcile proposed and recorded outcomes");
            questions.Add("Do these descriptions refer to the same acceptance criteria? Check aliases and scope.");
        }
        if (Opposed(contributions))
        {
            patterns.Add("Opposing actions");
            missing.Add("Conditions for opposing actions");
            questions.Add("Do these actions apply to different states, audiences or dates?");
        }
        if (members.Any(m=>m.Context?.IndependentDelivery==true))
            alternatives.Add("At least one item is recorded as independently deliverable.");
        if (members.Select(m=>Relationships.Canon(m.Context?.Outcome)).Where(s=>s.Length>0).Distinct().Count()>1)
        {
            missing.Add("Conflicting recorded outcomes");
            questions.Add("Which acceptance criteria reconcile the recorded outcomes?");
        }
        if (effort.ThresholdMd is decimal limit && effort.CombinedOnly &&
            members.Count(m=>m.Context is {IsRollup:false,EstimateMd:decimal md} &&
                md>=limit*0.9m && md<limit)>=3)
        {
            patterns.Add("Three or more estimates within 10% below threshold");
            questions.Add("How were these estimates derived? Check actual effort and rounding conventions.");
        }
    }
}
