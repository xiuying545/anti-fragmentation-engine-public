using System.Text.Json;
using AntiFragmentation;

internal static class WorkReadingChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var t=DateTimeOffset.UnixEpoch;
        var cfg=ScreeningConfig.Load();
        var pipeline=new AnalysisPipeline(cfg);
        var ix=new IncrementalIndex("fixture",1);
        var facts=new Dictionary<string,Context>();
        void Add(string id,string title,string body="",string? declared=null,decimal md=1)
        {
            ix.Apply(new(new(id,"Lab",t,title,body),1,true));
            facts[id]=new(EstimateMd:md,DeclaredKind:declared);
        }
        Add("A","Fix issue");
        Add("B","Resolve application crash");
        Add("C","Add new reporting functionality","","Repair");
        Add("D","Fix export issue","Previously working PDF export stopped working. Additionally require Excel export.");
        Add("E","Export","Expected: CSV export. Actual: unavailable.");
        Add("F","Fix incorrect alignment","Previously working. No new functionality required.");
        Add("G","Change visibility","Previously only editors could export. Allow all users to export.");
        Add("H","Investigate timeout issue");
        Add("I","Add new CSV export","Correction: CSV is out of scope. Restore existing PDF.");
        Add("J","Fix sensor","修复显示错误。同时新增批量导出。");
        Add("K","Upgrade framework version","Data migration across multiple services.",md:14);
        Add("L","Implement bulk upload functionality","Previously working import stopped working.");
        Add("M","Fix display","Currently only PDF is supported. Users require Excel export.");
        Add("N","Update tools","Restore PDF and add new Excel export.");
        Add("O","Add error handling to resolve application crash");
        Add("P","Add new image filter","","repair");
        var view=ix.Freeze(t);
        var policy=new ReviewPolicy(10);
        var offline=await pipeline.AnalyzeAsync(view,null,facts,policy:policy);
        var m=offline.Screening!.Routes.ToDictionary(r=>r.Id);
        check(m["A"].Kind=="Uncertain" && m["B"] is {Kind:"Repair",Action:"Provisional"},"A generic verb alone cannot prove repair");
        check(m["C"].Reasons.Contains("DECLARATION_CONFLICT") && m["C"].Action=="Review" &&
            offline.ClassificationChecks.Any(x=>x.Id=="C"),"Title alone can flag a declaration conflict offline");
        check(m["D"].Kind=="Mixed" && m["D"].Reading!.Changes.Select(d=>d.Kind).Distinct().Count()==2,
            "One description can contain distinct restoration and introduction");
        check(m["E"].Kind=="Uncertain","Expected and actual alone do not establish prior support");
        check(m["F"].Kind=="Repair" && m["F"].Action=="Low","Excluded change does not vote for expansion");
        check(m["G"].Reasons.Contains("VERIFY_SCOPE"),"An existing capability can expand to another role");
        check(m["H"].Kind=="Investigation","Investigation is a separate nature");
        check(m["I"].Kind=="Uncertain" && m["I"].Reasons.Contains("CHECK_WITHDRAWAL"),"Later exclusions need confirmation");
        check(m["J"].Kind=="Mixed" && m["J"].Reading!.Evidence.All(p=>
            (p.Field=="body"?view.Items["J"].Value.Body:view.Items["J"].Value.Title).Substring(p.Offset,p.Text.Length)==p.Text),
            "Mixed-language evidence preserves exact offsets");
        check(m["K"].Reasons.Contains("VERIFY_SCOPE") && offline.RuleAlerts.Any(a=>a.Code=="MD_ESTIMATE_OVER"),
            "Maintenance preserves effort and scope warnings");
        check(m["L"].Reasons.Contains("TITLE_BODY_CONFLICT") && m["M"].Reasons.Contains("TITLE_BODY_CONFLICT"),
            "Check both directions of title and body disagreement");

        check(m["N"].Kind=="Mixed" && m["N"].Reading!.Changes.Select(x=>x.Kind).SequenceEqual(new[]{"Repair","Feature"}),
            "Independent changes in one sentence retain separate evidence");
        check(m["O"].Action=="Batch" && m["O"].Kind=="Uncertain","Ambiguous title deserves a second look");
        check(m["P"].Reasons.Contains("DECLARATION_CONFLICT"),"Declared labels are case insensitive");
        check(m["I"].Reading!.Changes.Any(x=>x.NeedsConfirmation),"A withdrawn expansion cannot be assumed active");

        var inputs=new IncrementalIndex("mock",1);
        foreach(var id in new[]{"D","J"}) inputs.Apply(view.Items[id]);
        var small=inputs.Freeze(t);
        var calls=new List<string[]>();
        var model=new LocalModel("test",(request,ct)=>{
            var records=request.GetProperty("records").EnumerateArray().ToArray();
            calls.Add(records.Select(x=>x.GetProperty("id").GetString()!).ToArray());
            return Task.FromResult(JsonSerializer.Serialize(records.Reverse().Select(x=>{
                var id=x.GetProperty("id").GetString()!;
                var quote=x.GetProperty("sentences")[1].GetProperty("text").GetString()!;
                return new EvidenceOutput(id,1,[new(2,"Current",id=="J" && calls.Count==1?"wrong":quote)]);
            })));
        });
        var a=await pipeline.AnalyzeAsync(small,model,facts,policy:policy);
        check(a.Extractions.Length==2 && a.Extractions.All(x=>x.Status=="Extracted") &&
            calls.Count==2 && calls[1].SequenceEqual(["J"]),"One batch, retry only unsupported quotes, independent of order");
        await pipeline.AnalyzeAsync(small,model,facts,policy:policy);
        check(calls.Count==2,"Verified evidence cache avoids repeat inference");
        pipeline.ClearCache();
        var deferred=await pipeline.AnalyzeAsync(small,model,facts,policy:policy,extractionCallLimit:0);
        check(deferred.Pending==2 && deferred.Extractions.All(x=>x.Status=="Deferred"),"No budget is not a clean assessment");
        var partial=await pipeline.AnalyzeAsync(small,model,facts,policy:policy,budget:130,reserve:100);
        check(partial.Pending==2 && partial.Extractions.All(x=>x.Status=="Partial") && calls.Count==2,
            "Oversized input keeps local reading and never silently truncates");
        var bad=new LocalModel("bad",(request,ct)=>Task.FromResult("[]"));
        var rejected=await pipeline.AnalyzeAsync(small,bad,facts,policy:policy);
        check(rejected.Rejected==2 && rejected.Extractions.All(x=>x.Facts.Length==0),"Missing records cannot become accepted evidence");
        var broken=new LocalModel("offline",(request,ct)=>throw new TimeoutException());
        var failed=await pipeline.AnalyzeAsync(view,broken,facts,policy:policy);
        check(failed.Pending>0 && failed.RuleAlerts.Select(a=>a.Code).SequenceEqual(offline.RuleAlerts.Select(a=>a.Code)),
            "Failed inference preserves all deterministic effort alerts");
    }
}
