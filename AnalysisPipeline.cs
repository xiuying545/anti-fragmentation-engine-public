using System.Text.Json;
namespace AntiFragmentation;

public sealed record ClassificationCheck(string Id,long Revision,string Field,string Quote,string Question);
public sealed record Report(Graph Graph,Finding[] Findings,int Pending,int Rejected,string[] Sparse)
{
    public Extraction[] Extractions {get;init;}=[];
    public ScreeningResult? Screening { get; init; }
    public EffortAlert[] RuleAlerts { get; init; } = [];
    public RegistrationAlert[] RegistrationAlerts { get; init; } = [];
    public ReviewAnalysis[] Reviews { get; init; } = [];
    public Finding[] PotentialGroups { get; init; } = [];
    public ClassificationCheck[] ClassificationChecks { get; init; } = [];
}

public sealed class AnalysisPipeline
{
    public static CueStats[] Feedback(ScreeningResult report,IEnumerable<Correction> corrections)
        => Screening.Feedback(report,corrections);
    private readonly Screening? screening;
    private readonly int maxFragments;
    public AnalysisPipeline(ScreeningConfig? config=null)
    {
        if (config!=null) screening=new(config);
        maxFragments=config?.BatchFragments??int.MaxValue;
    }
    private readonly WorkExtractor extractor=new();
    private readonly IntentDiscovery discovery = new();
    public void ClearCache() { extractor.Clear(); discovery.Clear(); ClearComparisons(); }

    public async Task<Report> AnalyzeAsync(IndexView view,IIntentModel? model,
        IReadOnlyDictionary<string,Context> context,IEnumerable<Link>? links=null,
        Func<Fragment,int>? cost=null,int budget=4096,int reserve=512,int batchSize=24,
        string promptVersion="v1",CancellationToken ct=default,int pairBudget=12,ReviewPolicy? policy=null,
        ReviewHistory? history=null,IReadOnlyList<EvidenceReply>? evidence=null,
        IReadOnlySet<string>? deepAnalyze=null,int extractionCallLimit=32)
    {
        policy ??= new();
        policy.Validate();
        if (pairBudget<0) throw new ArgumentOutOfRangeException(nameof(pairBudget));
        if (evidence!=null)
            (context,links)=InvestigationPass.Run(view,context,links,evidence,ct);
        var alerts=EffortRules.Evaluate(view,context,policy,ct);
        var registrations=RegistrationRules.Evaluate(view,context,policy,ct);
        // Invalid estimates remain visible in the alerts but cannot offset valid work.
        context=context.Where(x=>view.Items.ContainsKey(x.Key)).ToDictionary(x=>x.Key,x=>x.Value with
        {
            EstimateMd=x.Value.EstimateMd<0 ? null : x.Value.EstimateMd,
            ActualMd=x.Value.ActualMd<0 ? null : x.Value.ActualMd,
            Origin=EffortRules.Reference(x.Value.Origin),
            Outcome=EffortRules.Reference(x.Value.Outcome),
            AcceptanceRef=EffortRules.Reference(x.Value.AcceptanceRef)
        },StringComparer.Ordinal);
        var localLinks=links?.ToArray()??[];
        var plan=screening?.Run(view,context,localLinks,policy,alerts,registrations,deepAnalyze,ct);
        var selected=plan?.Routes.Where(r=>r.Action is "Deep" or "Batch" or "Group")
            .Select(r=>r.Id).ToHashSet(StringComparer.Ordinal);
        if (extractionCallLimit<0 || budget<=reserve || reserve<0 || batchSize<1)
            throw new ArgumentOutOfRangeException("Invalid inference budget");
        Extraction[] extractions=[];
        Discovery analysis;
        if(plan!=null && model is IWorkEvidence local)
        {
            var inputs=plan.Routes.Where(r=>selected!.Contains(r.Id)).ToArray();
            extractions=await extractor.Run(inputs,local,promptVersion,budget-reserve,
                Math.Min(batchSize,maxFragments),extractionCallLimit,ct);
            // Extractions carry evidence only. Never invent a shared outcome to populate the graph.
            Fragment Stub(Extraction x)=>new(x.Id,x.Revision,"body",0,"");
            analysis=new([],extractions.Where(x=>x.Status is "Deferred" or "Partial" or "Failed").Select(Stub).ToArray(),
                extractions.Where(x=>x.Status=="Rejected").Select(Stub).ToArray());
            var extracted=extractions.ToDictionary(x=>x.Id);
            plan=plan with {Routes=plan.Routes.Select(r=>Reconcile(r,extracted.GetValueOrDefault(r.Id))).ToArray()};
        }
        else
        {
            var batches = BatchPlanner.Pack(view,cost ?? (p=>System.Text.Json.JsonSerializer
                .SerializeToUtf8Bytes(p).Length + 128),budget,reserve,Math.Min(batchSize,maxFragments),selected);
            analysis = model==null ? new Discovery([],batches.SelectMany(b=>b).ToArray(),[])
                : await discovery.RunAsync(batches,model,promptVersion,ct);
        }
        var graph = Relationships.Merge(view,analysis.Accepted,localLinks,ct:ct,policy:policy,context:context);
        graph = await Investigate(view,graph,analysis,model,promptVersion,pairBudget,context,policy.ThresholdMd,ct,plan);
        var byId = analysis.Accepted.ToLookup(h=>h.Id);
        // All signals for the same pair already live on its edge. Pick one presentation.
        static int Rank(string signal) => signal.Split('/',2)[0] switch
        {
            "verified"=>0, "outcome"=>1, "dependency"=>2, "scope"=>3, _=>4
        };
        var groups = Proposals.Expand(view,graph,policy:policy)
            .GroupBy(g=>JsonSerializer.Serialize(g.Members))
            .Select(g=>g.OrderBy(x=>Rank(x.Signal)).ThenBy(x=>x.Signal,StringComparer.Ordinal).First());
        static bool Recorded(Proposal g) => g.Signal.StartsWith("origin/",StringComparison.Ordinal) ||
            g.Signal.StartsWith("recorded/",StringComparison.Ordinal);
        var candidates=groups.ToArray();
        var findings = candidates.Where(g=>!Recorded(g)).Select(group =>
        {
            ct.ThrowIfCancellationRequested();
            return Proposals.Check(view,group,group.Members.SelectMany(id=>byId[id]),context,policy);
        }).ToArray();
        var sparse = view.Items.Values.Where(r=>string.IsNullOrWhiteSpace(r.Value.Title) &&
            string.IsNullOrWhiteSpace(r.Value.Body)).Select(r=>r.Value.Id).ToArray();
        // Keep classification separate. A solitary change cannot establish fragmentation.
        var checks=analysis.Accepted.Where(h=>!h.Uncertain && Relationships.Canon(h.ChangeNature)=="introduce"
                && context.TryGetValue(h.Id,out var facts) && facts.DeclaredRepair==true)
            .OrderBy(h=>h.Id,StringComparer.Ordinal).ThenBy(h=>h.Field,StringComparer.Ordinal)
            .ThenBy(h=>h.Offset).DistinctBy(h=>h.Id)
            .Select(h=>new ClassificationCheck(h.Id,h.Revision,h.Field,h.Quote,
                "Which previously supported behavior does this repair restore?")).ToArray();
        if(plan!=null)
        {
            var localChecks=plan.Routes.Where(r=>r.Reading!.Question!=null).Select(r=>{
                var quote=r.Reading!.Evidence.LastOrDefault(p=>p.Role=="Excluded") ??
                    r.Reading.Evidence.LastOrDefault(p=>r.Reading.Changes.Any(d=>d.Sentence==p.Number)) ??
                    r.Reading.Evidence.LastOrDefault();
                return new ClassificationCheck(r.Id,r.Revision,quote?.Field??"title",quote?.Text??"",r.Reading.Question!);
            });
            checks=localChecks.Concat(checks).DistinctBy(x=>x.Id).ToArray();
        }
        var potential=ChainReview.Build(view,graph,findings,byId,context,policy,ct);
        // Additional records may uncover a missed set. Keep the original explanation when already present.
        var covered=findings.Concat(potential).Select(f=>JsonSerializer.Serialize(f.Proposal.Members)).ToHashSet();
        findings=findings.Concat(candidates.Where(Recorded).Where(g=>covered.Add(JsonSerializer.Serialize(g.Members)))
            .Select(g=>Proposals.Check(view,g,g.Members.SelectMany(id=>byId[id]),context,policy))).ToArray();
        var reviews=findings.Concat(potential).Select(f=>
        {
            ct.ThrowIfCancellationRequested();
            return Reasoning.Assess(f,view,history);
        }).ToArray();
        return new(graph,findings,analysis.Pending.Length,analysis.Rejected.Length,sparse)
        {
            Extractions=extractions,
            Screening=plan,
            RuleAlerts=alerts,
            RegistrationAlerts=registrations,
            Reviews=reviews,
            ClassificationChecks=checks,
            PotentialGroups=potential
        };
    }
    private static Route Reconcile(Route r,Extraction? result)
    {
        if(result==null) return r;
        var reading=r.Reading!;
        string? flag=result.Status=="Extracted"?null:"EXTRACTION_"+result.Status.ToUpperInvariant();
        bool withdrawn=result.Facts.Any(f=>f.Role is "Excluded" or "Correction");
        bool expansion=result.Facts.Any(f=>f.Role=="Expansion");
        if(withdrawn) flag="CHECK_WITHDRAWAL";
        else if(expansion && (reading.DeclaredKind=="Repair" || r.Kind=="Repair" || result.Facts.Any(f=>f.Role=="Restoration")))
            flag="MODEL_CONFLICT";
        if(flag==null) return r;
        return r with {
            Reasons=r.Reasons.Append(flag).Distinct().ToArray(),
            Reading=reading with {Question=withdrawn?"Which changes are still in scope?":
                reading.Question??"Can the originally supported behavior be verified?"}
        };
    }

    // Probe a bounded number of unlinked neighbors. A path is a question, never proof.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,PairVerdict> comparisons = new();
    public void ClearComparisons() => comparisons.Clear();

    internal async Task<Graph> Investigate(IndexView view,Graph graph,Discovery discovery,
        IIntentModel? model,string prompt,int budget,IReadOnlyDictionary<string,Context> facts,
        decimal? threshold,CancellationToken ct,ScreeningResult? plan=null)
    {
        var limited = (graph.LimitedIds ?? []).Concat(discovery.Pending.Select(p=>p.Id))
            .Concat(discovery.Rejected.Select(p=>p.Id)).ToHashSet(StringComparer.Ordinal);
        Graph Finish(IEnumerable<Edge> all) => new(all.OrderBy(e=>e.A,StringComparer.Ordinal)
            .ThenBy(e=>e.B,StringComparer.Ordinal).ToArray(),limited.Count>0)
            { LimitedIds=limited.Order(StringComparer.Ordinal).ToArray() };
        if (model is not IPairModel { SupportsPairs:true } judge) return Finish(graph.Edges);

        var byId = discovery.Accepted.ToLookup(h=>h.Id);
        var edges = graph.Edges.ToDictionary(e=>(e.A,e.B));
        var neighbors = graph.Edges.Where(e=>e.Relation==Relation.Dependency ||
            e.Signals.Any(s=>s.StartsWith("artifact/",StringComparison.Ordinal) ||
                s.StartsWith("outcome/",StringComparison.Ordinal)))
            .Where(e=>e.Relation!=Relation.Unrelated)
            .SelectMany(e=>new[]{(e.A,e.B),(e.B,e.A)}).ToLookup(x=>x.Item1,x=>x.Item2);
        foreach (var hub in neighbors)
        {
            ct.ThrowIfCancellationRequested();
            var ids=hub.Order(StringComparer.Ordinal).Take(9).ToArray();
            if (ids.Length>8) limited.Add(hub.Key);
            for (int i=0;i<Math.Min(8,ids.Length);i++)
            for (int j=i+1;j<Math.Min(8,ids.Length);j++)
            {
                var a=ids[i]; var b=ids[j];
                if ((view.Items[a].Value.Created-view.Items[b].Value.Created).Duration()>TimeSpan.FromDays(14)) continue;
                edges.TryAdd((a,b),new(a,b,Relation.Uncertain,["neighbor"]));
            }
        }
        PairInput Input(string id)
        {
            var row=view.Items[id];
            static string Clip(string s,int n) => s.Length<=n ? s : s[..(char.IsHighSurrogate(s[n-1])?n-1:n)];
            return new(id,row.Revision,Clip(row.Value.Title,300),Clip(row.Value.Body,900),
                byId[id].OrderBy(x=>x.Field,StringComparer.Ordinal).ThenBy(x=>x.Offset).Take(3).ToArray());
        }
        static bool Has(PairInput p,string quote) => !string.IsNullOrWhiteSpace(quote) &&
            (p.Title.Contains(quote,StringComparison.Ordinal) || p.Body.Contains(quote,StringComparison.Ordinal)
            || p.Intent.Any(h=>h.Quote.Contains(quote,StringComparison.Ordinal)));

        static int Priority(Edge e)
        {
            if (e.Signals.Any(s=>s.StartsWith("outcome/",StringComparison.Ordinal) ||
                s.StartsWith("artifact/",StringComparison.Ordinal))) return 0;
            if (e.Signals.Any(s=>s.StartsWith("hint/outcome/",StringComparison.Ordinal) ||
                s.StartsWith("hint/goal/",StringComparison.Ordinal))) return 1;
            return e.Signals.Contains("neighbor") ? 2 : 3;
        }
        bool CombinedRisk(Edge e) =>
            threshold is decimal limit &&
            facts.TryGetValue(e.A,out var a) && !a.IsRollup && a.EstimateMd is decimal x &&
            facts.TryGetValue(e.B,out var b) && !b.IsRollup && b.EstimateMd is decimal y &&
            x>0 && y>0 && x<limit && y<limit && x>limit-y;

        var ranked=plan?.Pairs.Where(p=>p.Eligible).ToDictionary(p=>(p.A,p.B),p=>p.Score);
        var manual=plan?.Routes.Where(r=>r.Action=="Deep").Select(r=>r.Id).ToHashSet();
        if(plan!=null)
        {
            var incomplete=plan.Routes.Where(r=>r.Reasons.Any(x=>x.StartsWith("EXTRACTION_",StringComparison.Ordinal) ||
                x=="CHECK_WITHDRAWAL")).Select(r=>r.Id).ToHashSet();
            manual!.ExceptWith(incomplete);
            foreach(var key in ranked!.Keys.Where(k=>incomplete.Contains(k.A)||incomplete.Contains(k.B)).ToArray())
                ranked.Remove(key);
        }
        if (ranked!=null)
            foreach (var (a,b) in ranked.Keys)
                edges.TryAdd((a,b),new(a,b,Relation.Uncertain,["screened"]));
        var candidates=edges.Values
            .Where(e=>ranked==null || ranked.ContainsKey((e.A,e.B)) ||
                manual!.Contains(e.A) && manual.Contains(e.B) && !e.Signals.Contains("conflict"))
            .Where(e=>e.Relation is not (Relation.Unrelated or Relation.Dependency or Relation.Duplicate))
            .OrderByDescending(e=>ranked?.GetValueOrDefault((e.A,e.B))??0)
            .ThenBy(Priority).ThenByDescending(CombinedRisk)
            .ThenBy(e=>e.A,StringComparer.Ordinal).ThenBy(e=>e.B,StringComparer.Ordinal).ToArray();
        foreach (var edge in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var a=Input(edge.A); var b=Input(edge.B);
            var cacheKey=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new {model.Version,prompt,a,b})));
            void Abstain(string reason)
            {
                limited.Add(edge.A); limited.Add(edge.B);
                edges[(edge.A,edge.B)]=edge with { Relation=Relation.Uncertain,
                    Deferred=reason };
            }
            try
            {
                bool cached=comparisons.TryGetValue(cacheKey,out var verdict);
                if (!cached)
                {
                    if (budget<=0) { Abstain("budget"); continue; }
                    budget--;
                    verdict=await judge.CompareAsync(a,b,ct);
                }
                if (verdict==null || verdict.A!=a.Id || verdict.B!=b.Id ||
                    !Enum.TryParse<Relation>(verdict.Relation,false,out var kind) || kind.ToString()!=verdict.Relation ||
                    !Enum.IsDefined(kind) || !Has(a,verdict.QuoteA) || !Has(b,verdict.QuoteB) ||
                    string.IsNullOrWhiteSpace(verdict.Explanation) ||
                    (kind==Relation.Complementary && string.IsNullOrWhiteSpace(verdict.Outcome)) ||
                    (kind==Relation.Dependency && verdict.DependsOnFrom!=a.Id && verdict.DependsOnFrom!=b.Id) ||
                    (kind!=Relation.Dependency && verdict.DependsOnFrom!=null))
                    throw new JsonException("Invalid pair evidence.");
                if (!cached)
                {
                    if (comparisons.Count>=4096) comparisons.Clear();
                    comparisons[cacheKey]=verdict;
                }
                var signals=edge.Signals.Where(s=>!s.StartsWith("outcome/",StringComparison.Ordinal)).ToList();
                if (kind==Relation.Complementary) signals.Add("verified/"+Relationships.Canon(verdict.Outcome));
                if (kind==Relation.Dependency) signals.Add("dependency");
                if (kind==Relation.Uncertain) { Abstain("uncertain"); continue; }
                edges[(a.Id,b.Id)] = edge with { Relation=kind,Signals=signals.ToArray(),Verdict=verdict,
                    DependsOnFrom=kind==Relation.Dependency ? [verdict.DependsOnFrom!] : [] };
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is JsonException or TimeoutException or HttpRequestException or OperationCanceledException)
            { Abstain(ex is JsonException ? "invalid" : "unavailable"); }
        }
        ct.ThrowIfCancellationRequested();
        return Finish(edges.Values);
    }
}
