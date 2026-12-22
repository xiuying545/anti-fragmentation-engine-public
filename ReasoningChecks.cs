using AntiFragmentation;

internal static class ReasoningChecks
{
    private static readonly EvidenceReply[] Snapshot=[
        new("A",1,new(Origin:"shared",EstimateMd:99),[new("A","hidden")]),
        new("B",1,new(Origin:"shared",EstimateMd:6)),
        new("C",0,new(Origin:"shared")),
        new("hidden",1,new(Origin:"shared"))];

    public static async Task Run(Action<bool,string> check)
    {
        var now=DateTimeOffset.UnixEpoch.AddYears(50);
        var index=new IncrementalIndex("lab",1);
        foreach (string id in new[]{"A","B","C"})
            index.Apply(new(new(id,"Lab",now,"Stage "+id),1,true));
        index.Apply(new(new("hidden","Lab",now,"hidden"),1,false));
        var view=index.Freeze(now);
        var pipeline=new AnalysisPipeline();
        Link[] links=[new("B","A"),new("C","B")];
        var facts=view.Items.Keys.ToDictionary(id=>id,id=>new Context(EstimateMd:8,
            Outcome:"Publish mosaic",Origin:"request-1",Capability:"imaging",IndependentDelivery:false));
        Task<Report> Analyze(ReviewHistory? history=null) =>
            pipeline.AnalyzeAsync(view,null,facts,links,policy:new(20),history:history);
        var initial=await Analyze();
        var group=initial.PotentialGroups.Single();
        var score=initial.Reviews.Single(x=>x.Key==group.Proposal.Key);
        check(initial.Reviews.Length==initial.Findings.Length+1 &&
            score.Dimensions.Select(d=>d.Weight).SequenceEqual(new[]{25,20,15,15,10,5,10}),"07 seven weighted dimensions");
        check(score.Coverage==90 && score.Score==100 && score.Minimum==90 && score.Maximum==100 &&
            score.Risk=="High" && score.Recommendation=="Clarify","07 missing history excluded and indirect review guarded");
        check(score.Removals.Single(r=>r.Id=="A").Affected.SequenceEqual(new[]{"B","C"}) &&
            score.Removals.Single(r=>r.Id=="C").Affected.Length==0,"07 transitive removal follows direction");
        check(score.Requirement.Outcome=="Publish mosaic" && score.Requirement.Steps.Length==3 &&
            score.Investigations.Any(q=>q.Dimension=="Historical Precedent"),"07 reconstruction and missing evidence");
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            var store=new ReviewStore(Path.Combine(folder.FullName,"history.json"));
            var saved=store.Upsert(group,now.AddDays(-2));
            store.Record(saved.Key,1,new("r","confirmed",Resolution.Accept,now.AddDays(-1)),_=>true);
            check((await Analyze(store.History(now,_=>true))).Reviews.All(r=>r.Cases.Length==0),
                "09 exclude the current members from precedent");
            var other=new IncrementalIndex("lab",1);
            var otherFacts=new Dictionary<string,Context>();
            foreach (string id in new[]{"X","Y","Z"})
            {
                other.Apply(new(new(id,"Lab",now,"Stage "+id),1,true));
                otherFacts[id]=facts["A"] with { Origin="request-2" };
            }
            async Task<ReviewAnalysis> Compare(ReviewHistory h) =>
                (await pipeline.AnalyzeAsync(other.Freeze(now),null,otherFacts,
                    [new("Y","X"),new("Z","Y")],policy:new(20),history:h)).Reviews.Single(r=>r.Removals.Length==3);
            check((await Compare(store.History(now,_=>true))).Coverage==100 &&
                (await Compare(store.History(now,id=>id!="B"))).Coverage==90 &&
                (await Compare(store.History(now.AddDays(-3),_=>true))).Cases.Length==0,
                "09 authorized past decisions only");
        }
        finally { folder.Delete(true); }
        facts["A"]=facts["A"] with { IndependentDelivery=true,Outcome="Different",Origin="other" };
        var mixed=(await Analyze()).Reviews.Single(r=>r.Removals.Length==3);
        check(mixed.Requirement.Outcome==null && mixed.Score<100 &&
            mixed.Hypotheses.Any(h=>h.CounterEvidence.Length>0),"07 contradictory facts challenge the hypothesis");
        var enriched=await pipeline.AnalyzeAsync(view,null,new Dictionary<string,Context>
            {["A"]=new(EstimateMd:7)},evidence:Snapshot);
        check(enriched.Findings.Single().Brief!.Effort.KnownMd==13 &&
            enriched.Findings.Single().Proposal.Members.SequenceEqual(new[]{"A","B"}),
            "07 local snapshot ignores invisible and stale records and preserves current estimates");
        var independent=view.Items.Keys.ToDictionary(id=>id,id=>new Context(EstimateMd:1,
            Origin:"separate-"+id,Outcome:"result-"+id,IndependentDelivery:true,HasFunctionalDependency:false));
        var opposite=await pipeline.AnalyzeAsync(view,null,independent,links,policy:new(20));
        var challenged=opposite.Reviews.Single(r=>r.Removals.Length==3);
        check(challenged.Dimensions[1].Support==null && challenged.Minimum==5 &&
            challenged.Maximum==35 && challenged.Risk=="Low" && challenged.Recommendation=="Clarify",
            "07 dependency conflict stays unresolved even with low weighted risk");
        facts.Clear();
        var sparse=(await Analyze()).Reviews.Single(r=>r.Removals.Length==3);
        check(sparse.Coverage==25 && sparse.Minimum==25 && sparse.Maximum==100 &&
            sparse.Risk=="Undetermined" && sparse.Recommendation=="Clarify","07 sparse evidence cannot authorize consolidation");
    }
}
