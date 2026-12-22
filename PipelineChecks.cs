using System.Text.Json;
using AntiFragmentation;

internal static class PipelineChecks
{
    private sealed class Fixture(string version) : IIntentModel
    {
        public int Calls;
        public string Version => version;
        public Task<string> AnalyzeAsync(string promptVersion,IReadOnlyList<Fragment> input,CancellationToken ct)
        {
            Calls++;
            if (version=="offline") throw new TimeoutException();
            if (version=="invalid") return Task.FromResult("invalid");
            return Task.FromResult(JsonSerializer.Serialize(input.Select(p=>new Hypothesis(p.Id,p.Revision,
                p.Field,p.Offset,p.Text,p.Id=="A" ? "schedule" : "align","tiles","sky mosaic",false,ChangeNature:version=="brief" ? "introduce" : null))));
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        var t = new DateTimeOffset(2030,2,1,0,0,0,TimeSpan.Zero);
        await VerifyPairs(check,t);
        await VerifyAssessment(check,t);
        var x = TextFeatures.Extract(new("F","Lab",t,"Do not enable SKY-42",
            "Header\nHeader\napi_key=fictional\nMirror"));
        check(x.Tokens.Count(q=>q.Normalized=="header")==1 && x.Artifacts.Contains("SKY-42") &&
            x.Title.ContainsKey(new(Channel.Phrase,"do not enable")) && !x.Value.Body.Contains("fictional") &&
            x.Value.Body.IndexOf("Mirror",StringComparison.Ordinal)==x.Tokens.Last().Offset,"01 redaction and offsets");

        VersionedItem Row(string id,string title,long rev=1,string? anchor=null) =>
            new(new(id,id,t,title,Anchor:anchor),rev,true);
        var index = new IncrementalIndex("demo",1);
        var a = Row("A","Schedule exposures");
        var b = Row("B","Align tiles");
        index.Apply(a);
        index.Apply(Row("B","Schedule schedule"));
        var original = index.Freeze(t);
        check(original.GetSeed("A")!.Terms.Single(q=>q.Key.Value=="schedule").Df==2,"02 document frequency");
        b = b with { Revision=2 };
        check(index.Apply(b) && !index.Apply(b) && !index.Apply(Row("B","stale")),"02 replay");
        var view = index.Freeze(t);
        check(new CandidateReader(view).Find("A")!.Hits.Length==0 &&
            new CandidateReader(original).Find("A")!.Hits.Length==1,"03 versioned retrieval");
        var model = new Fixture("demo");
        var pipeline = new AnalysisPipeline();
        var context = new Dictionary<string,Context>{{"A",new()},{"B",new()}};
        var result = await pipeline.AnalyzeAsync(view,model,context,batchSize:1);
        var finding = result.Findings.Single();
        await LocalModelChecks.Run(finding,check);
        check(model.Calls==2 && result.Graph.Edges.Single().Relation==Relation.Complementary,
            "04-05 independent discovery across batches without shared words");
        await pipeline.AnalyzeAsync(view,model,context);
        check(model.Calls==2,"04 cache by revision");
        check((await pipeline.AnalyzeAsync(view,new Fixture("offline"),context)).Pending==2,"04 offline");
        check((await pipeline.AnalyzeAsync(view,new Fixture("invalid"),context)).Rejected==2,"04 malformed");
        try
        {
            IntentDiscovery.Validate(JsonSerializer.Serialize(new[]{new Hypothesis("A",1,"title",0,
                "invented","x","y","z",false)}),[new("A",1,"title",0,"original")]);
            throw new Exception("Fabrication accepted");
        }
        catch (JsonException) { check(true,"04 unsupported quote rejected"); }
        var split = BatchPlanner.Pack(view,p=>p.Text.Length,10,2).ToArray();
        check(split.All(batch=>batch.Sum(p=>p.Text.Length)<=8) &&
            string.Concat(split.SelectMany(r=>r).Where(p=>p.Id=="A").Select(p=>p.Text))==a.Value.Title,"04 budget");
        check((await pipeline.AnalyzeAsync(view,model,context,[new("A","B",true)])).Findings.Length==0,
            "05 conflict veto");
        var bridge = new IncrementalIndex("demo",1);
        bridge.Apply(Row("A","one",anchor:"ab"));
        bridge.Apply(Row("B","two",anchor:"ab") with { Identifiers=new[]{"bc"} });
        bridge.Apply(Row("C","three",anchor:"bc"));
        var pairs = await pipeline.AnalyzeAsync(bridge.Freeze(t),null,context);
        check(pairs.Findings.Length==2 && pairs.Findings.All(f=>f.Members.Length==2 && f.Priority=="Clarify"),
            "06 no transitive merge and lexical fallback");
        context["B"]=context["A"]=new(Incident:"STAR-9");
        var alternative = (await pipeline.AnalyzeAsync(view,model,context)).Findings.Single();
        check(finding.Priority=="Review first" && alternative.Alternatives.Single().Contains("STAR-9")
            && alternative.Priority=="Inspect","07 shared incident");
        var folder = Directory.CreateTempSubdirectory("synthetic-");
        try
        {
            var file = Path.Combine(folder.FullName,"queue.json");
            var queue = new WorkQueue(file);
            queue.Enqueue("A","scan",1,t);
            var first = queue.Lease(t,TimeSpan.FromMinutes(1))!;
            queue = new WorkQueue(file);
            var later = t.AddMinutes(2);
            var second = queue.Lease(later,TimeSpan.FromMinutes(1))!;
            check(!queue.Commit(first,later,"bad") && queue.Renew(second,later,TimeSpan.FromMinutes(2))
                && queue.Commit(second,later,"ok") && queue.Snapshot().Single().Output=="ok","08 resume and stale lease");
            queue.Enqueue("B","scan",1,DateTimeOffset.UnixEpoch);
            await queue.DrainAsync(2,(_,_)=>Task.FromResult("done"),default);
            check(queue.Snapshot().All(w=>w.Output!=null),"08 worker pool");
            var store = new ReviewStore(Path.Combine(folder.FullName,"reviews.json"));
            var saved = store.Upsert(finding,t);
            var decision = new Decision("Reviewer","Separate experiments",Resolution.Dismiss,t);
            store.Record(saved.Key,saved.Version,decision,_=>true);
            check(store.Upsert(finding,t).Decision==decision,"09 suppress replay");
            try { store.Record(saved.Key,saved.Version,decision,_=>true); throw new Exception("Duplicate write"); }
            catch (InvalidOperationException) { check(true,"09 optimistic concurrency"); }
            var seeds = new HashSet<string>{"A"};
            check(store.Upsert(alternative,t).Version==2 &&
                store.List(t,t.AddDays(1),seeds,_=>true).Length==1 &&
                store.List(t,t.AddDays(1),seeds,id=>id=="A",true).Length==0 &&
                store.List(t,t.AddDays(1),seeds,_=>true,true).Length==2,"09 reopen and permission check");
            var policy = new Dictionary<DataClass,TimeSpan>{{DataClass.Feature,TimeSpan.FromDays(7)}};
            var expiry = new[]{"A","B","C","D"}.Select(id=>new Expiry(id,DataClass.Feature,t,Open:id=="D")).ToArray();
            var dry = RetentionJob.Sweep(expiry,t.AddDays(8),policy,store.ProtectedIds());
            var purge = RetentionJob.Sweep(expiry,t.AddDays(8),policy,store.ProtectedIds(),false,
                tryRemove:r=>bridge.Apply(Row(r.Key,"",2) with { Deleted=true }));
            check(dry.Removed==0 && dry.Eligible.SequenceEqual(new[]{"C"}) && purge.Removed==1 &&
                bridge.Freeze(t).Count==2 && !bridge.Apply(Row("C","obsolete")),"10 protected retention and tombstone");
            var metrics = QualityReport.Measure([new("A","Lab",true,true,false,10,1),
                new("B","Lab",false,null,true,20,0)],[("A","B"),("B","C")],[("B","A")]);
            check(metrics.KnownPairRecall==0.5 && metrics.Precision==1 && metrics.Unlabelled==1 &&
                QualityReport.Measure([],[],[]).KnownPairRecall==null,"10 denominators");
        }
        finally { folder.Delete(true); }
    }
    private sealed class Judge(string mode) : IIntentModel, IPairModel
    {
        public int Calls;
        public bool SupportsPairs => true;
        public string Version=>mode;
        public Task<string> AnalyzeAsync(string prompt,IReadOnlyList<Fragment> input,CancellationToken ct)
        {
            if (input.Any(x=>x.Id=="Z")) throw new TimeoutException();
            return Task.FromResult(JsonSerializer.Serialize(input.Select(p=>new Hypothesis(
                p.Id,p.Revision,p.Field,p.Offset,p.Text,"step"+p.Id,"component"+p.Id,
                "output"+p.Id,false,Aliases:mode=="hub" ? [] : ["mosaic export"]))));
        }
        public Task<PairVerdict> CompareAsync(PairInput a,PairInput b,CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new PairVerdict(a.Id,b.Id,mode switch {
                "unrelated"=>"Unrelated", "depends"=>"Dependency", _=>"Complementary" },
                a.Title,mode=="bad"?"fabricated":b.Title,"Separate contributions","mosaic export",
                mode=="depends"?b.Id:null));
        }
    }

    private static async Task VerifyPairs(Action<bool,string> check,DateTimeOffset t)
    {
        var index=new IncrementalIndex("example",1);
        index.Apply(new(new("A","Optics",t,"Plan exposures","Set cadence"),1,true));
        index.Apply(new(new("B","Compute",t,"Align tiles"),1,true));
        index.Apply(new(new("Z","Archive",t,"Timeout"),1,true));
        index.Apply(new(new("X","Lab",t,"Invisible"),1,false));
        var view=index.Freeze(t);
        var context=view.Items.Keys.ToDictionary(id=>id,_=>new Context());
        check(BatchPlanner.Pack(view,p=>p.Text.Length).Single().Single(p=>p.Field=="body")
            .TitleContext=="Plan exposures","04 body carries title context");
        var pipeline=new AnalysisPipeline();
        var model=new Judge("ok");
        var result=await pipeline.AnalyzeAsync(view,model,context,batchSize:1);
        check(result.Findings.Single().Proposal.Signal=="verified/mosaic export" && model.Calls==1,
            "05 alias with two source quotes");
        check(result.Pending==1 && result.Graph.Partial && result.Findings.Single().Completeness=="Complete",
            "07 isolated failure does not taint another finding");
        await pipeline.AnalyzeAsync(view,model,context,batchSize:1);
        check(model.Calls==1,"05 cached comparison");
        pipeline.ClearCache();
        await pipeline.AnalyzeAsync(view,model,context,batchSize:1);
        check(model.Calls==2,"05 comparison cache invalidated");
        var denied=await pipeline.AnalyzeAsync(view,new Judge("bad"),context,batchSize:1);
        check(denied.Findings.Length==0 && denied.Graph.Edges.Single().Verdict==null,"05 fabricated pair quote rejected");
        var independent=await pipeline.AnalyzeAsync(view,new Judge("unrelated"),context,batchSize:1);
        check(independent.Findings.Length==0 && independent.Graph.Edges.Single().Relation==Relation.Unrelated,
            "05 unrelated repairs veto");
        var dependency=await pipeline.AnalyzeAsync(view,new Judge("depends"),context,batchSize:1);
        check(dependency.Graph.Edges.Single().DependsOnFrom.Single()=="B","05 inferred direction");
        var explicitLink=await pipeline.AnalyzeAsync(view,null,context,[new("B","A")]);
        check(explicitLink.Graph.Edges.Single().DependsOnFrom.Single()=="B","05 explicit direction");
        var capped=new Judge("capped");
        var deferred=await pipeline.AnalyzeAsync(view,capped,context,batchSize:1,pairBudget:0);
        check(deferred.Graph.Partial && capped.Calls==0 && deferred.Findings.Length==0,"05 pair budget exhausted");
        var combined=new IncrementalIndex("demo",1);
        combined.Apply(new(new("A","Lab",t,"Plan exposures",Anchor:"sky-27"),1,true));
        combined.Apply(new(new("B","Lab",t,"Align tiles",Anchor:"sky-27"),1,true));
        var merged=await pipeline.AnalyzeAsync(combined.Freeze(t),model,context);
        check(merged.Findings.Single().Proposal.Signal=="verified/mosaic export" &&
            merged.Findings.Single().Proposal.Edges.Single().Signals.Contains("artifact/sky-27"),
            "06 verified finding keeps artifact evidence without duplicate");
        var links=new[]{new Link("A","Z"),new Link("Z","B")};
        var hub=new Judge("hub");
        var probe=await pipeline.AnalyzeAsync(view,hub,context,links,batchSize:1);
        check(hub.Calls==1 && probe.Graph.Edges.Any(e=>e.Signals.Contains("neighbor") && e.Verdict!=null)
            && probe.Findings.All(f=>f.Members.Length==2),"06 one-hop probe without transitive merge");
        var veto=await pipeline.AnalyzeAsync(view,hub,context,links.Append(new("B","A",true)),batchSize:1);
        check(veto.Graph.Edges.Single(e=>e.A=="A" && e.B=="B").Relation==Relation.Unrelated,
            "06 explicit conflict takes precedence");
    }
    private static async Task VerifyAssessment(Action<bool,string> check,DateTimeOffset t)
    {
        var index=new IncrementalIndex("observatory",1);
        index.Apply(new(new("A","Optics",t,"Schedule exposures"),1,true));
        index.Apply(new(new("B","Lab",t.AddDays(2),"Align tiles"),1,true));
        var view=index.Freeze(t.AddDays(2));
        var context=new Dictionary<string,Context> {
            ["A"]=new(EstimateMd:12,Project:"North",ParentChecked:true,DeclaredRepair:true),
            ["B"]=new(EstimateMd:9,Project:"South",ParentChecked:true)
        };
        var pipeline=new AnalysisPipeline();
        var model=new Fixture("brief");
        var single=new IncrementalIndex("standalone",1);
        single.Apply(new(new("A","Optics",t,"Introduce automatic exposures"),1,true));
        var one=await pipeline.AnalyzeAsync(single.Freeze(t),model,context);
        check(one.Findings.Length==0 && one.ClassificationChecks.Single().Quote=="Introduce automatic exposures",
            "07 separately surface a single possible type mismatch");
        pipeline.ClearCache();
        var report=await pipeline.AnalyzeAsync(view,model,context,policy:new ReviewPolicy(20));
        var finding=report.Findings.Single();
        var brief=finding.Brief!;
        check(brief.Effort is {KnownMd:21,Estimated:2,Eligible:2,Status:"Above",VarianceMd:1,CombinedOnly:true},
            "07 combined estimate and excess");
        check(brief.Effort.Sensitivity.All(i=>i.ChangesThreshold) &&
            brief.Effort.Sensitivity.Select(i=>i.WithoutMd).SequenceEqual(new decimal[]{9,12}),
            "07 remove-one sensitivity");
        check(brief.Effort.Timeline.Select(x=>x.KnownMd).SequenceEqual(new decimal?[]{12,21}) &&
            brief.CreationSpan==TimeSpan.FromDays(2) && brief.KnownTeams==2 && brief.KnownProjects==2,
            "07 dated accumulation and scope");
        check(brief.ProposedOutcome=="sky mosaic" && brief.Contributions.Length==2 &&
            brief.Patterns.Contains("No parent found in checked scope"),"07 outcome reconstruction");

        Finding Evaluate(string nature,decimal threshold=20)
        {
            var quotes=finding.Members.SelectMany(m=>m.Quotes).Select(h=>h with {
                ChangeNature=nature, Component=h.Id=="A"?"Capture":"Processing",Actor="Observer",Goal="Build mosaic" });
            return Proposals.Check(view,finding.Proposal,quotes,context,new(threshold));
        }
        var added=Evaluate("introduce");
        check(added.Priority=="Review first" && added.Brief!.Patterns.Contains("Possible classification mismatch")
            && added.Brief.Components.Length==2,"07 distinct functions and declared repair mismatch");
        var restoration=Evaluate("restore");
        check(restoration.Priority=="Inspect" && restoration.Alternatives.Length>0,"07 restoration counterevidence");
        var a=context["A"]; var b=context["B"];
        context["A"]=a with {Incident="SKY-9"};
        context["B"]=b with {Incident="SKY-9"};
        check(Evaluate("restore").Brief!.NextStep=="Check independent explanations","07 same effort different explanation");
        context["A"]=a;
        context["B"]=b with {EstimateMd=null,ParentChecked=false};
        var sparse=Evaluate("modify");
        check(sparse.Priority=="Clarify" && sparse.Brief!.Effort is {KnownMd:12,Estimated:1,Status:"Unknown",VarianceMd:null}
            && !sparse.Brief.Patterns.Contains("No parent found in checked scope"),"07 missing is unknown");
        check(Evaluate("modify",10).Brief!.Effort is {Status:"Above",CombinedOnly:false,VarianceMd:null},
            "07 known lower bound above threshold");
        context["B"]=b with {IsRollup=true};
        check(Evaluate("modify",12).Brief!.Effort is {Status:"At",KnownMd:12,Eligible:1,ExcludedRollups.Length:1},
            "07 rollup excluded and exact threshold");
        context["A"]=a with {EstimateMd=null};
        check(Evaluate("modify").Brief!.Effort.KnownMd==null,"07 unknown total is not zero");
        context["A"]=a with {EstimateMd=-1};
        try { Evaluate("modify"); throw new Exception("Negative estimate accepted"); }
        catch(ArgumentOutOfRangeException) { check(true,"07 negative estimate rejected"); }
        var other=new IncrementalIndex("example",2);
        other.Apply(new(new("A","Lab",t,"Observe stars"),1,true));
        other.Apply(new(new("B","Lab",t,"Repair rover"),1,true));
        context["A"]=a; context["B"]=b;
        check((await pipeline.AnalyzeAsync(other.Freeze(t),null,context,policy:new(1))).Findings.Length==0,
            "07 effort alone never creates a relationship");
    }
}
