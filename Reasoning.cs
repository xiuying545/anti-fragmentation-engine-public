namespace AntiFragmentation;

public sealed record Dimension(string Name,int Weight,decimal? Support,string Evidence);
public sealed record RequirementStep(string Id,string Title,Contribution[] Sources);
public sealed record Reconstruction(string? Outcome,string Basis,RequirementStep[] Steps);
public sealed record Removal(string Id,string[] Affected,decimal? RemainingKnownMd,bool? IndependentDelivery);
public sealed record Explanation(string Hypothesis,string[] Support,string[] CounterEvidence,string Verify);
public sealed record Investigation(string Dimension,string Question);
public sealed record Perspective(string Role,string[] Observations);
public sealed record ReviewAnalysis(string Key,Dimension[] Dimensions,decimal? Score,int Coverage,
    decimal Minimum,decimal Maximum,string Recommendation,Reconstruction Requirement,
    Removal[] Removals,Explanation[] Hypotheses,Perspective[] Perspectives,
    Investigation[] Investigations,CaseMatch[] Cases)
{
    // Only display a band when all completions of the unknown dimensions agree.
    public string Risk => Coverage<60 ? "Undetermined" : Minimum>=70 ? "High" :
        Maximum<40 ? "Low" : Minimum>=40 && Maximum<70 ? "Moderate" : "Undetermined";
}

internal static class Reasoning
{
    internal static ReviewAnalysis Assess(Finding f,IndexView view,ReviewHistory? history)
    {
        var brief=f.Brief!;
        var effort=brief.Effort;
        var facts=f.Members.Select(m=>m.Context).ToArray();
        var ids=f.Proposal.Members;
        var cases=history?.Match(f,view.AsOf)??[];
        var dependencies=f.Proposal.Edges.Where(e=>e.Relation==Relation.Dependency).ToArray();
        var downstream=dependencies.SelectMany(e=>e.DependsOnFrom.Select(from=>
            (Required:from==e.A?e.B:e.A,Dependent:from))).ToLookup(x=>x.Required,x=>x.Dependent);
        Removal Remove(MemberEvidence member)
        {
            var seen=new HashSet<string>{member.Id};
            var queue=new Queue<string>();
            queue.Enqueue(member.Id);
            while (queue.TryDequeue(out var id))
                foreach (var next in downstream[id])
                    if (seen.Add(next)) queue.Enqueue(next);
            seen.Remove(member.Id);
            return new(member.Id,seen.Order(StringComparer.Ordinal).ToArray(),
                effort.Sensitivity.FirstOrDefault(i=>i.Id==member.Id)?.WithoutMd,member.Context?.IndependentDelivery);
        }
        var removals=f.Members.Select(Remove).ToArray();
        var steps=f.Members.Select(m=>new RequirementStep(m.Id,view.Items[m.Id].Value.Title,
            brief.Contributions.Where(c=>c.Id==m.Id).ToArray())).ToArray();
        var dimensions=new List<Dimension>();
        var questions=new List<Investigation>();
        void Add(string name,int weight,decimal? support,string evidence,string question)
        {
            dimensions.Add(new(name,weight,support,evidence));
            if (support==null) questions.Add(new(name,question));
        }
        var outcomes=facts.Select(c=>c?.Outcome?.Trim()).Where(x=>!string.IsNullOrWhiteSpace(x)).ToArray();
        bool conflict=outcomes.Distinct(StringComparer.OrdinalIgnoreCase).Count()>1;
        bool confirmed=!conflict && outcomes.Length==ids.Length;
        var proposed=brief.ProposedOutcome;
        bool consistent=proposed!=null && outcomes.All(o=>Relationships.Canon(o)==Relationships.Canon(proposed));
        bool cited=consistent && steps.All(s=>s.Sources.Any(c=>c.Quote.Contains(proposed!,StringComparison.OrdinalIgnoreCase)));
        bool complementary=consistent && !f.Proposal.Partial && f.Strength=="Complementary" &&
            steps.All(s=>s.Sources.Length>0);
        string? outcome=confirmed?outcomes[0]:!conflict && consistent?proposed:null;
        var requirement=new Reconstruction(outcome,confirmed?"Recorded outcome":conflict?"Conflicting records":
            cited?"Shared excerpt":outcome!=null?"Proposed interpretation":"Unknown",steps);
        Add("Shared Outcome",25,confirmed?1m:conflict?0m:cited || complementary?0.5m:null,
            requirement.Basis,"Which single result requires every step?");
        if (!confirmed && outcome!=null && (cited || complementary))
            questions.Add(new("Shared Outcome","Confirm the proposed result against acceptance criteria."));

        bool dependencyKnown=facts.All(c=>c?.HasFunctionalDependency!=null);
        int declared=facts.Count(c=>c?.HasFunctionalDependency==true);
        bool directed=dependencies.Length>0;
        bool inconsistent=dependencies.SelectMany(e=>e.DependsOnFrom)
            .Any(id=>f.Members.Any(m=>m.Id==id && m.Context?.HasFunctionalDependency==false));
        int linked=dependencies.SelectMany(e=>new[]{e.A,e.B}).Distinct().Count();
        Add("Functional Dependency",20,inconsistent?null:directed?(decimal)linked/ids.Length:dependencyKnown?(decimal)declared/ids.Length:null,
            inconsistent?"Recorded independence conflicts with directed links":$"{linked} of {ids.Length} members on directed links, {declared} declared dependent",
            "Which steps require another step in this group?");
        var delivery=facts.Select(c=>c?.IndependentDelivery).ToArray();
        int independent=delivery.Count(x=>x==true);
        int joint=delivery.Count(x=>x==false);
        Add("Independent Deliverability",15,delivery.Any(x=>x==null)?null:(decimal)joint/ids.Length,
            $"{independent} independent, {joint} require joint delivery","Can each item ship and be accepted separately?");
        var origins=facts.Select(c=>c?.Origin?.Trim()).ToArray();
        int distinct=origins.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).Count();
        Add("Requirement Origin",15,origins.Any(string.IsNullOrWhiteSpace)?null:distinct==1?1m:0m,
            $"{distinct} distinct source references","Which original request covers each item?");
        Add("Combined Effort",10,effort.Status switch {"Above"=>1m,"At" or "Below"=>0m,_=>null},
            effort.Status,"Confirm comparable estimates, copies and the applicable threshold.");
        Add("Temporal Relationship",5,brief.Patterns.Contains("Concentrated creation")?1m:0m,
            FormattableString.Invariant($"{brief.CreationSpan.TotalDays:0.##} days"),"Check creation dates.");
        int accepted=cases.Count(c=>c.Decision==nameof(Resolution.Accept));
        Add("Historical Precedent",10,cases.Length==0?null:(decimal)accepted/cases.Length,
            $"{accepted} accepted of {cases.Length} comparable decisions","Are there comparable resolved cases in this capability?");
        int coverage=dimensions.Where(d=>d.Support!=null).Sum(d=>d.Weight);
        decimal points=dimensions.Sum(d=>d.Weight*(d.Support??0));
        decimal? score=coverage==0?null:Math.Round(100*points/coverage,2);
        var positive=dimensions.Where(d=>d.Support>0).Select(d=>d.Name).ToArray();
        var negative=dimensions.Where(d=>d.Support<1).Select(d=>d.Name).Concat(f.Alternatives).ToArray();
        var explanations=new List<Explanation>
        {
            new("Single requirement",positive,negative,"Can the result be accepted without any of these items?"),
            new("Independent changes",independent>0?[$"{independent} independently deliverable"]:[],
                directed?["Directed links"]:[],"Show separate acceptance criteria for each change.")
        };
        foreach (var alternative in f.Alternatives)
            explanations.Add(new("Existing scope or separate explanation",[alternative],
                brief.Patterns.Contains("Possible new behavior")?["Possible new behavior"]:[],
                "Does the existing explanation cover every step?"));
        if (effort.PossibleDuplicates.Length>0)
            explanations.Add(new("Repeated records",effort.PossibleDuplicates,[],"Which estimate is authoritative?"));
        if (directed)
            explanations.Add(new("Separate work sharing a prerequisite",["Directed links"],
                confirmed?["Same recorded outcome"]:[],"Does the prerequisite support other independent uses?"));
        if (brief.Patterns.Contains("Concentrated creation"))
            explanations.Add(new("Shared delivery window",["Concentrated creation"],
                distinct==1 && origins.All(o=>!string.IsNullOrWhiteSpace(o))?["Single source reference"]:[],
                "Is timing explained by a scheduled release?"));
        var perspectives=new Perspective[]
        {
            new("Outcome",[requirement.Basis,..steps.Select(s=>s.Title)]),
            new("Dependency",removals.Where(r=>r.Affected.Length>0)
                .Select(r=>$"Without {r.Id} check {string.Join(", ",r.Affected)}").ToArray()),
            new("Delivery",[dimensions[2].Evidence,dimensions[3].Evidence]),
            new("Effort",[effort.Status,..effort.Missing.Select(id=>"No estimate for "+id)]),
            new("Challenge",[..negative,..f.Missing])
        };
        // Scores summarize evidence. They must never promote a partial finding.
        string recommendation=f.Priority=="Clarify" || coverage<60 || inconsistent ? "Clarify" :
            conflict || independent>0 || distinct>1 || f.Alternatives.Length>0 || points<70 ? "Inspect" : f.Priority;
        return new(f.Proposal.Key,dimensions.ToArray(),score,coverage,Math.Round(points,2),
            Math.Round(points+100-coverage,2),recommendation,requirement,removals,explanations.ToArray(),
            perspectives,questions.OrderByDescending(q=>dimensions.First(d=>d.Name==q.Dimension).Weight).ToArray(),cases);
    }
}
