using AntiFragmentation;
using System.Text.Json;

internal static class RecoveryChecks
{
    private sealed class Model(bool duplicate=false) : IIntentModel, IPairModel
    {
        public string Version => "recovery";
        public string? Compared { get; private set; }
        public bool SupportsPairs => true;
        public List<string> Requests { get; } = [];
        public Task<string> AnalyzeAsync(string prompt,IReadOnlyList<Fragment> input,CancellationToken ct)
        {
            Requests.Add(string.Concat(input.Select(f=>f.Id)));
            if (duplicate) input=[..input,input[0]];
            return Task.FromResult(JsonSerializer.Serialize(input.Select(f=>new Hypothesis(
                f.Id,f.Revision,f.Field,f.Offset,f.Id=="B" && Requests.Count==1 ? "invented" : f.Text,
                f.Id,"image","composite",false))));
        }
        public Task<PairVerdict> CompareAsync(PairInput a,PairInput b,CancellationToken ct)
        {
            Compared=a.Id+b.Id;
            throw new TimeoutException();
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        var t=DateTimeOffset.UnixEpoch;
        var index=new IncrementalIndex("recovery",1);
        void Add(string id,string title,string? anchor=null) =>
            index.Apply(new(new(id,"Lab",t,title,Anchor:anchor),1,true));
        Add("A","Schedule exposures");
        Add("B","Align tiles");
        var facts=new Dictionary<string,Context>
        {
            ["A"]=new(EstimateMd:8), ["B"]=new(EstimateMd:9),
            ["C"]=new(EstimateMd:7), ["D"]=new(EstimateMd:5)
        };
        var pipeline=new AnalysisPipeline();
        var model=new Model();
        var pair=index.Freeze(t);
        var duplicate=new Model(true);
        var ambiguous=await new IntentDiscovery().RunAsync([[new("A",1,"title",0,"Schedule")]],duplicate,"v1");
        check(ambiguous.Accepted.Length==0 && ambiguous.Rejected.Length==1 && duplicate.Requests.Count==2,
            "04 ambiguous duplicate rejected after one retry");
        var report=await pipeline.AnalyzeAsync(pair,model,facts,pairBudget:0);
        check(model.Requests.Count==2 && model.Requests[1]=="B" && report.Rejected==0,
            "04 retry only the invalid fragment");
        check(report.Findings.Single().Priority=="Clarify" && report.Graph.Edges.Single().Deferred=="budget",
            "05 retain unverified outcome when budget runs out");
        report=await pipeline.AnalyzeAsync(pair,model,facts);
        check(model.Requests.Count==2 && report.Findings.Single().Proposal.Partial &&
            report.Graph.Edges.Single().Deferred=="unavailable","05 timeout keeps evidence and cached intents");

        Add("C","Render mosaic");
        Add("D","Publish composition");
        var view=index.Freeze(t);
        var ranked=new Model();
        var rankedFacts=new Dictionary<string,Context>(facts) { ["A"]=new(EstimateMd:1) };
        await new AnalysisPipeline().AnalyzeAsync(view,ranked,rankedFacts,pairBudget:1,policy:new(15));
        check(ranked.Compared=="BC","05 spend the first comparison on combined exposure");
        Link[] links=[new("B","A"),new("C","B"),new("D","C")];
        var result=await pipeline.AnalyzeAsync(view,null,facts,links,policy:new(20));
        var trail=result.PotentialGroups.Single();
        check(result.Findings.Length==3 && trail.Priority=="Clarify" &&
            trail.Brief!.Effort is {KnownMd:29,CombinedOnly:true},"06 separate multi-step review");
        check((await pipeline.AnalyzeAsync(view,null,facts,[..links,new("A","D",true)]))
            .PotentialGroups.Length==0,"06 conflict across endpoints vetoes a chain");
        var goals=new IncrementalIndex("goals",1);
        const string goal="publish a panorama";
        foreach (var id in new[]{"A","B","C"})
            goals.Apply(new(new(id,"Lab",t,id+" to "+goal),1,true));
        var snapshot=goals.Freeze(t);
        var quotes=snapshot.Items.Values.Select(r=>new Hypothesis(r.Value.Id,1,"title",0,
            r.Value.Title,"step",r.Value.Id,"output "+r.Value.Id,false,Goal:goal)).ToArray();
        var hints=Relationships.Merge(snapshot,quotes);
        check(hints.Edges.All(e=>e.Signals.Contains("hint/goal/"+goal)) && hints.Edges.Length==3 &&
            !Proposals.Expand(snapshot,hints).Any(),"05 quoted goal schedules review only");
        var graph=Relationships.Merge(snapshot,quotes,links.Take(2));
        var chain=ChainReview.Build(snapshot,graph,[],quotes.ToLookup(q=>q.Id),facts,null,default).Single();
        check(chain.Brief!.ProposedOutcome==goal && chain.Priority=="Clarify","06 reconstruct cited shared goal");
        quotes[0]=quotes[0] with {Goal="unsupported goal"};
        check(ChainReview.Build(snapshot,graph,[],quotes.ToLookup(q=>q.Id),facts,null,default)
            .Single().Brief!.ProposedOutcome==null,"06 no reconstruction from incomplete evidence");
        index=new("copies",1);
        Add("A","Align tiles","sky-27");
        Add("B","Align tiles","sky-27");
        var copies=await pipeline.AnalyzeAsync(index.Freeze(t),null,facts,policy:new(10));
        check(copies.Findings.Single().Brief!.Effort is {KnownMd:null,Status:"Unknown",
            PossibleDuplicates.Length:2},"07 possible copies cannot inflate effort");
    }
}
