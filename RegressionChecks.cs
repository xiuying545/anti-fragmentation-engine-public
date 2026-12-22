using System.Text.Json;
using AntiFragmentation;

internal static class RegressionChecks
{
    private sealed class Extractor(bool oppose) : IIntentModel
    {
        public string Version=>oppose?"opposite":"normal";
        public Task<string> AnalyzeAsync(string version,IReadOnlyList<Fragment> rows,CancellationToken ct)
            => Task.FromResult(JsonSerializer.Serialize(rows.Select(r=>new Hypothesis(r.Id,r.Revision,
                r.Field,r.Offset,r.Text,r.Id=="A"?"enable":oppose?"disable":"publish",
                "rendering","rendering availability",false))));
    }
    public static async Task Run(Action<bool,string> check)
    {
        var t=DateTimeOffset.UnixEpoch;
        var facts=new Dictionary<string,Context>{{"A",new(EstimateMd:6)},{"B",new(EstimateMd:6)}};
        Task<Report> RunPair(int days,bool opposite=false,Link[]? links=null,int window=30)
        {
            var index=new IncrementalIndex("test",1);
            index.Apply(new(new("A","App",t,"Enable rendering"),1,true));
            index.Apply(new(new("B","Core",t.AddDays(days),opposite?"Disable rendering":"Publish mosaic"),1,true));
            return new AnalysisPipeline().AnalyzeAsync(index.Freeze(t.AddDays(100)),new Extractor(opposite),
                facts,links,policy:new(10,OutcomeDays:window));
        }
        var conflict=(await RunPair(0,true)).Findings.Single();
        check(conflict.Priority=="Clarify" && conflict.Brief!.Patterns.Contains("Opposing actions"),"Opposing actions require conditions");
        check((await RunPair(8)).Findings.Length==1 && (await RunPair(30)).Findings.Length==1 &&
              (await RunPair(31)).Findings.Length==0 && (await RunPair(8,window:7)).Findings.Length==0,
              "Outcome window inclusive and configurable");
        Link[] linked=[new("B","A")];
        var finding=(await RunPair(15,links:linked)).Findings.Single();
        var edge=finding.Proposal.Edges.Single();
        check(edge.Signals.Contains("dependency") && edge.Signals.Contains("outcome/rendering availability") &&
            edge.DependsOnFrom.SequenceEqual(new[]{"B"}),"One finding preserves both signals and direction");
        check((await RunPair(90,links:linked)).Findings.Length==1 &&
              (await RunPair(91,links:linked)).Findings.Length==0,"Directed links use their own boundary");
        check((await RunPair(15,links:[new("A","B",true)])).Findings.Length==0,"Explicit conflict veto across weeks");
        var longer=(await RunPair(15,links:linked,window:7)).Findings.Single();
        check(longer.Proposal.Key==finding.Proposal.Key && longer.Proposal.Signal!=finding.Proposal.Signal,
            "Membership survives a change of primary signal");
        facts["A"]=facts["A"] with {Outcome="Frame capture"};
        var mismatch=await RunPair(8);
        check(mismatch.Findings.Single().Priority=="Clarify" &&
            mismatch.Reviews.Single().Recommendation=="Clarify" &&
            mismatch.Findings.Single().Brief!.Patterns.Contains("Outcome needs reconciliation"),
            "Model and recorded outcome disagreement needs review");
        facts["A"]=new(EstimateMd:6,IndependentDelivery:true);
        check((await RunPair(8)).Findings.Single().Priority!="Review first","Independent delivery challenges joint scope");
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new ReviewStore(Path.Combine(dir.FullName,"cases.json"));
            var old=finding with {Proposal=finding.Proposal with {Key="legacy"}};
            var path=Path.Combine(dir.FullName,"legacy.json");
            File.WriteAllText(path,JsonSerializer.Serialize(new[]{new Review("legacy",5,t,old,null)}));
            var legacy=new ReviewStore(path);
            var changed=legacy.Upsert(longer,t.AddHours(1));
            check(changed.Version==6 && legacy.List(t,t.AddDays(1),new HashSet<string>{"A"},_=>true)
                .Single().Key==changed.Key,"Legacy case follows a signal change without a second open review");
            try {legacy.Record("legacy",5,new("r","old",Resolution.Accept,t),_=>true);throw new Exception("obsolete key");}
            catch(InvalidOperationException) {check(true,"Superseded signal cannot be decided");}
            var updated=legacy.Upsert(finding,t.AddHours(2));
            check(updated.Version==7 && updated.Key==changed.Key &&
                legacy.Upsert(finding,t.AddHours(3)).Version==7,"Signal change reopens once and exact replay is idempotent");
            var stale=longer with {Members=longer.Members.Select(m=>m with {Revision=0}).ToArray()};
            try {legacy.Upsert(stale,t.AddHours(4));throw new Exception("stale evidence");}
            catch(InvalidOperationException) {check(true,"Older item revisions cannot supersede a new signal");}
            var saved=store.Upsert(finding,t);
            var pending=store.Record(saved.Key,1,new("alice","missing scope",Resolution.RequestEvidence,t.AddHours(1)),_=>true);
            var decision=new Decision("bob","verified acceptance",Resolution.Accept,t.AddDays(1));
            try { store.Record(saved.Key,pending.Version,decision,id=>id=="A"); throw new Exception("permission"); }
            catch(UnauthorizedAccessException) { check(true,"Recheck scope permissions"); }
            try { store.Record(saved.Key,1,decision,_=>true); throw new Exception("stale page"); }
            catch(InvalidOperationException) {check(true,"Stale page cannot bypass evidence request");}
            var winners=0;
            Parallel.For(0,8,i=>
            {
                try
                {
                    store.Record(saved.Key,pending.Version,decision,_=>true);
                    Interlocked.Increment(ref winners);
                }
                catch(InvalidOperationException) { }
            });
            check(winners==1,"Only one concurrent resolution succeeds");
            Review[] List(bool all)=>store.List(t,t.AddDays(2),new HashSet<string>{"A"},_=>true,all);
            check(List(true).Last().Version==3 && List(false).Length==0 &&
                List(true).Where(r=>r.Decision!=null).Select(r=>r.Decision!.Action).SequenceEqual(new[]{Resolution.RequestEvidence,Resolution.Accept}),
                "Resolve evidence request and preserve both decisions");
            try { store.Record(saved.Key,1,decision,_=>true); throw new Exception("replay"); }
            catch(InvalidOperationException) { check(true,"Reject stale resolution"); }
        }
        finally {dir.Delete(true);}
        var ix=new IncrementalIndex("test",1);
        var group=new Dictionary<string,Context>();
        foreach (var id in new[]{"A","B","C"})
        {
            ix.Apply(new(new(id,"App",t.AddDays(group.Count*35),id),1,true));
            group[id]=new(EstimateMd:9.5m,AcceptanceRef:"REF-1",Outcome:"mosaic");
        }
        var report=await new AnalysisPipeline().AnalyzeAsync(ix.Freeze(t.AddDays(90)),null,group,policy:new(10));
        check(report.Findings.Single().Brief!.Patterns.Any(p=>p.Contains("10%")) &&
            report.Findings.Single().Priority=="Clarify","Cross-month estimate pattern stays advisory");
    }
}
