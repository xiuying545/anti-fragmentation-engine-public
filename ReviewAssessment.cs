namespace AntiFragmentation;

// Effort is supplied by the host in comparable person-days. Rollups include child work.
public sealed record ReviewPolicy(decimal? ThresholdMd = null, int ConcentrationDays = 7,
    int OutcomeDays = 30, int LinkedDays = 90, int EffortWindowDays = 7)
{
    internal void Validate()
    {
        if (EffortWindowDays is <1 or >3650 || ThresholdMd<=0 || ConcentrationDays<1 || OutcomeDays is <1 or >3650 ||
            LinkedDays<OutcomeDays || LinkedDays>3650) throw new ArgumentOutOfRangeException(nameof(ReviewPolicy));
    }
}
public sealed record Milestone(DateOnly CreatedUtc, decimal? KnownMd, int Missing);
public sealed record Impact(string Id, decimal WithoutMd, bool ChangesThreshold, string[] Dependents);
public sealed record EffortSummary(decimal? KnownMd, int Estimated, int Eligible, string[] Missing,
    string[] ExcludedRollups, decimal? ThresholdMd, string Status, decimal? VarianceMd,
    bool CombinedOnly, Milestone[] Timeline, Impact[] Sensitivity)
{
    public string[] PossibleDuplicates { get; init; } = [];
}
public sealed record Contribution(string Id,string Action,string Object,string? Component,
    string? Actor,string? Goal,string Change,string Field,string Quote);
public sealed record ReviewBrief(string? ProposedOutcome, Contribution[] Contributions,
    string[] Components, int KnownTeams, int KnownProjects, TimeSpan CreationSpan,
    EffortSummary Effort, string[] Patterns, string[] Questions, string NextStep);

internal static class ReviewAssessment
{
    private static EffortSummary Measure(MemberEvidence[] members,Proposal proposal,IndexView view,
        decimal? threshold)
    {
        foreach (var m in members)
            if (m.Context?.EstimateMd<0) throw new ArgumentOutOfRangeException(nameof(Context.EstimateMd));
        // A duplicate verdict does not establish which estimate is authoritative.
        var copies=proposal.Edges.Where(e=>e.Relation==Relation.Duplicate)
            .SelectMany(e=>new[]{e.A,e.B}).ToHashSet(StringComparer.Ordinal);
        var leaves=members.Where(m=>m.Context?.IsRollup!=true && !copies.Contains(m.Id)).ToArray();
        var excluded=members.Where(m=>m.Context?.IsRollup==true).Select(m=>m.Id).ToArray();
        var missing=leaves.Where(m=>m.Context?.EstimateMd==null).Select(m=>m.Id).ToArray();
        var known=leaves.Where(m=>m.Context?.EstimateMd!=null).ToArray();
        decimal? total=known.Length==0 ? null : known.Sum(m=>m.Context!.EstimateMd!.Value);
        bool complete=copies.Count==0 && missing.Length==0 && leaves.Length>0;
        bool exceeds=total>threshold;
        string status=threshold==null ? "Unconfigured" : exceeds ? "Above" :
            !complete ? "Unknown" : total==threshold ? "At" : "Below";
        bool combined=exceeds && complete && known.All(m=>m.Context!.EstimateMd<threshold);
        var steps=new List<Milestone>();
        decimal sum=0;
        int gaps=0, observed=0;
        foreach (var day in leaves.GroupBy(m=>DateOnly.FromDateTime(view.Items[m.Id].Value.Created.UtcDateTime))
                     .OrderBy(g=>g.Key))
        {
            foreach (var m in day)
                if (m.Context?.EstimateMd is decimal value) { sum+=value; observed++; }
                else gaps++;
            steps.Add(new(day.Key,observed>0 ? sum : null,gaps));
        }
        var impacts=known.Select(m=>
        {
            decimal rest=total!.Value-m.Context!.EstimateMd!.Value;
            var dependents=proposal.Edges.Where(e=>e.Relation==Relation.Dependency && (e.A==m.Id || e.B==m.Id))
                .SelectMany(e=>e.DependsOnFrom).Where(id=>id!=m.Id).Distinct().Order(StringComparer.Ordinal).ToArray();
            return new Impact(m.Id,rest,complete && exceeds && rest<=threshold,dependents);
        }).OrderBy(i=>i.WithoutMd).ThenBy(i=>i.Id,StringComparer.Ordinal).ToArray();
        return new(total,known.Length,leaves.Length,missing,excluded,threshold,status,
            complete ? total-threshold : null,combined,steps.ToArray(),impacts)
            { PossibleDuplicates=copies.Order(StringComparer.Ordinal).ToArray() };
    }

    internal static Finding Enrich(Finding source, IndexView view, ReviewPolicy policy)
    {
        var members=source.Members;
        var proposal=source.Proposal;
        var effort=Measure(members,proposal,view,policy.ThresholdMd);
        var alternatives=new SortedSet<string>(source.Alternatives,StringComparer.Ordinal);
        var questions=new List<string>();
        var patterns=new List<string>();
        var missing=source.Missing.ToList();
        if (effort.PossibleDuplicates.Length>0)
        {
            missing.Add("Confirm separate effort for "+string.Join(", ",effort.PossibleDuplicates));
            questions.Add("Which estimates refer to the same work?");
        }
        if (proposal.Signal=="chain")
        {
            missing.Add("Independent delivery has not been checked");
            questions.Add("Which steps can be delivered and accepted independently?");
        }
        var created=members.Select(m=>view.Items[m.Id].Value.Created).ToArray();
        var span=created.Max()-created.Min();
        static string[] Unique(IEnumerable<string?> values) => values.Where(v=>!string.IsNullOrWhiteSpace(v))
            .Select(v=>v!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        int teams=Unique(members.Select(m=>m.Team)).Length;
        int projects=Unique(members.Select(m=>m.Context?.Project)).Length;
        string? outcome=proposal.Signal.StartsWith("outcome/",StringComparison.Ordinal) ||
            proposal.Signal.StartsWith("verified/",StringComparison.Ordinal)
            ? proposal.Signal.Split('/',2)[1] : null;
        var contributions=new List<Contribution>();
        foreach (var m in members)
        foreach (var h in m.Quotes.Where(h=>!h.Uncertain && !string.IsNullOrWhiteSpace(h.Action)
                     && !string.IsNullOrWhiteSpace(h.Object)))
        {
            bool related=outcome==null || Relationships.Canon(h.Outcome)==outcome ||
                (h.Aliases??[]).Any(a=>Relationships.Canon(a)==outcome) ||
                proposal.Edges.Any(e=>e.Verdict!=null && (e.A==m.Id && h.Quote.Contains(e.Verdict.QuoteA,StringComparison.Ordinal)
                    || e.B==m.Id && h.Quote.Contains(e.Verdict.QuoteB,StringComparison.Ordinal)));
            if (!related) continue;
            string change=Relationships.Canon(h.ChangeNature);
            if (change is not ("introduce" or "modify" or "restore" or "remove")) change="unknown";
            contributions.Add(new(m.Id,h.Action!,h.Object!,h.Component,h.Actor,h.Goal,change,h.Field,h.Quote));
        }

        var components=Unique(contributions.Select(x=>x.Component));
        bool allContribute=members.All(m=>contributions.Any(c=>c.Id==m.Id));
        if (proposal.Signal=="chain")
        {
            var shared=contributions.Where(c=>c.Goal?.Trim() is {Length: >=8 and <=160} g &&
                    c.Quote.Contains(g,StringComparison.OrdinalIgnoreCase))
                .GroupBy(c=>Relationships.Canon(c.Goal))
                .Where(g=>g.Select(c=>c.Id).Distinct().Count()==members.Length)
                .Select(g=>g.Key).ToArray();
            if (shared.Length==1) outcome=shared[0];
        }
        ScopeChecks.Evaluate(members,contributions,outcome,effort,patterns,questions,missing,alternatives);
        if (outcome!=null)
        {
            patterns.Add("Shared outcome hypothesis");
            questions.Add($"Do these changes jointly deliver {outcome}, or can they ship independently?");
            if (!allContribute) missing.Add("Outcome evidence missing for one or more members");
        }
        else questions.Add("What single result, if any, requires these items together?");
        if (teams>1) patterns.Add("Cross-team");
        if (projects>1) patterns.Add("Cross-project");
        if (span<=TimeSpan.FromDays(policy.ConcentrationDays)) patterns.Add("Concentrated creation");
        if (components.Length>1 && allContribute && outcome!=null)
        {
            patterns.Add("Multiple functional components");
            questions.Add("Which step would fail if a component were delivered separately?");
        }
        if (proposal.Edges.Any(e=>e.Relation==Relation.Dependency)) patterns.Add("Directed dependency");
        if (contributions.Any(c=>c.Change=="introduce")) patterns.Add("Possible new behavior");
        if (allContribute && contributions.All(c=>c.Change=="restore"))
            alternatives.Add("All described contributions may restore existing behavior.");
        else if (contributions.Any(c=>c.Change=="restore"))
            questions.Add("Which repairs can be separated from new behavior?");
        if (members.Any(m=>m.Context?.DeclaredRepair==true &&
            contributions.Any(c=>c.Id==m.Id && c.Change=="introduce")))
        {
            patterns.Add("Possible classification mismatch");
            questions.Add("What prior behavior is the reported repair restoring?");
        }
        if (members.Any(m=>m.Context?.ParentChecked!=true && string.IsNullOrWhiteSpace(m.Context?.Parent)))
            questions.Add("Is an existing parent already covering this scope?");
        else if (members.All(m=>string.IsNullOrWhiteSpace(m.Context?.Parent)))
            patterns.Add("No parent found in checked scope");
        else if (members.Any(m=>string.IsNullOrWhiteSpace(m.Context?.Parent)) ||
            Unique(members.Select(m=>m.Context?.Parent)).Length>1)
            questions.Add("Do the existing parent records cover every contribution?");

        if (members.Any(m=>m.Context?.DeclaredRepair==true) && contributions.Any(c=>c.Change=="restore") &&
            contributions.Any(c=>c.Change=="introduce"))
            alternatives.Add("The group may mix maintenance with new scope.");
        if (effort.Status=="Above") patterns.Add("Known effort above threshold");
        if (effort.CombinedOnly) patterns.Add("Combined effort only");
        if (effort.Missing.Length>0 && (policy.ThresholdMd!=null || effort.Estimated>0))
            questions.Add("Can estimates be supplied for "+string.Join(", ",effort.Missing)+"?");
        var pivotal=effort.Sensitivity.Where(x=>x.ChangesThreshold).Select(x=>x.Id).ToArray();
        if (pivotal.Length>0)
            questions.Add("Removing any one of these changes the threshold result. Confirm membership: "+string.Join(", ",pivotal));
        if (effort.Status=="Unknown") missing.Add("Insufficient comparable effort estimates");
        if (alternatives.Count>0) questions.Add("Does the alternative explanation account for every contribution?");
        bool supported=source.Strength=="Complementary" && allContribute && outcome!=null;
        bool signal=effort.Status=="Above" || patterns.Contains("Possible classification mismatch");
        string priority=missing.Count>0 ? "Clarify" : alternatives.Count>0 || !supported ? "Inspect" :
            policy.ThresholdMd==null || signal ? "Review first" : "Inspect";
        string next=priority=="Clarify" ? "Collect missing evidence" :
            alternatives.Count>0 ? "Check independent explanations" :
            priority=="Review first" ? "Review possible consolidation" : "Verify scope and dependencies";
        return source with { Priority=priority,Completeness=missing.Count==0?"Complete":"Partial",
            Missing=missing.ToArray(),Alternatives=alternatives.ToArray(),
            Brief=new(outcome,contributions.ToArray(),components,teams,projects,span,
                effort,patterns.ToArray(),questions.ToArray(),next) };
    }
}
