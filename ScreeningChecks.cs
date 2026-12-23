using AntiFragmentation;
using System.Text.Json;

internal static class ScreeningChecks
{
    private sealed class Probe : IIntentModel,IPairModel
    {
        public bool SupportsPairs=>true;
        public List<(string,string)> Compared=new();
        public Task<PairVerdict> CompareAsync(PairInput a,PairInput b,CancellationToken ct)
        {
            Compared.Add((a.Id,b.Id));
            return Task.FromResult(new PairVerdict(a.Id,b.Id,"Similar",a.Title,b.Title,"shared text"));
        }
        public string Version=>"probe";
        public List<string[]> Calls=new();
        public Task<string> AnalyzeAsync(string version,IReadOnlyList<Fragment> rows,CancellationToken ct)
        {
            Calls.Add(rows.Select(r=>r.Id).ToArray());
            return Task.FromResult(JsonSerializer.Serialize(rows.Select(r=>new Hypothesis(r.Id,r.Revision,
                r.Field,r.Offset,r.Text,null,null,null,true))));
        }
    }
    public static async Task Run(Action<bool,string> check)
    {
        var cfg=ScreeningConfig.Load() with {BatchFragments=2};
        var t=DateTimeOffset.UnixEpoch;
        var ix=new IncrementalIndex("lab",1);
        var facts=new Dictionary<string,Context>();
        void Add(string id,string title,string body="",int day=0,bool visible=true,decimal md=1)
        {
            ix.Apply(new(new(id,id=="E"?"South":"North",t.AddDays(day),title,body),1,visible));
            facts[id]=new(EstimateMd:md,Project:"Test");
        }
        Add("A","Fix broken lens");
        Add("B","Fix mosaic","Introduce new functionality");
        Add("C","Cleanup cache");
        Add("D","Mosaic renderer - frontend");
        Add("E","Mosaic renderer - backend",day:7);
        Add("F","Fix alignment",md:12);
        Add("G","Prefix samples");
        Add("H","Fix missing frame","add new output",visible:false);
        Add("I","Implement orbit index");
        facts["I"]=facts["I"] with {DeclaredRepair=true};
        var view=ix.Freeze(t.AddDays(31));
        var pipeline=new AnalysisPipeline(cfg);
        var probe=new Probe();
        var policy=new ReviewPolicy(10);
        var r=await pipeline.AnalyzeAsync(view,probe,facts,policy:policy);
        var s=r.Screening!;
        var map=s.Routes.ToDictionary(x=>x.Id);
        check(map["A"].Action=="Provisional" && map["C"].Action=="Provisional" && map["G"].Kind=="Uncertain","Local screening uses word boundaries");
        check(map["B"].Kind=="Mixed" && map["I"].Action=="Review","Conflicting declarations route to inference");
        check(map["F"].Action=="Review" && r.RuleAlerts.Single().Code=="MD_ESTIMATE_OVER","Effort warning survives local classification");
        check(s.Pairs.Single() is {Score:25,A:"D",B:"E"} && map["E"].Action=="Group","Cross-group components, inclusive window");
        check(probe.Calls.All(x=>x.Length<=2) && probe.Calls.SelectMany(x=>x).ToHashSet().SetEquals(["B","D","E"]),
            "Only selected visible records reach the model");
        var n=probe.Calls.Count;
        await pipeline.AnalyzeAsync(view,probe,facts,policy:policy);
        check(probe.Calls.Count==n,"Repeat selected analysis uses cached fragments");
        await pipeline.AnalyzeAsync(view,probe,facts,policy:policy,deepAnalyze:new HashSet<string>{"A","H"});
        check(probe.Calls.Skip(n).SelectMany(x=>x).SequenceEqual(new[]{"A"}),"Manual analysis respects visibility");
        check(probe.Compared.SequenceEqual(new[]{("D","E")}),"Pair routing and cache exclude unrelated records");
        var strict=await new AnalysisPipeline(cfg with {LinkMinimum=26}).AnalyzeAsync(view,null,facts,policy:policy);
        check(strict.Screening!.Routes.Single(x=>x.Id=="D").Action=="Review","Tuning thresholds preserves independent alerts");
        var offline=await pipeline.AnalyzeAsync(view,null,facts,[new("D","E",true)],policy:policy);
        check(offline.Screening!.Pairs.Length==0 && offline.RuleAlerts.Length==1 && offline.Pending>0,
            "Contradictions suppress pair scoring, offline checks stay visible");
        var feedback=AnalysisPipeline.Feedback(s,[new(s.Version,"A",1,"Repair"),new(s.Version,"A",1,"Feature"),
            new(s.Version,"B",2,"Repair"),new("old","B",1,"Feature")]);
        check(feedback.Single(x=>x.Rule=="restore") is {Reviewed:1,Disagreed:1},"Feedback counts latest matching revision once");
    }
}
