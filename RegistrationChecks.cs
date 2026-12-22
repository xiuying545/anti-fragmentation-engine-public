using AntiFragmentation;

internal static class RegistrationChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var t=DateTimeOffset.UnixEpoch;
        var ix=new IncrementalIndex("sample",1);
        var facts=new Dictionary<string,Context>();
        void Add(string id,string title,string body="",string? origin=null,string? parent=null,int day=0,bool visible=true)
        {
            ix.Apply(new(new(id,"Same group",t.AddDays(day),title,body),1,visible));
            facts[id]=new(EstimateMd:2,Origin:origin,Parent:parent);
        }
        var policy=new ReviewPolicy(10,OutcomeDays:7);
        RegistrationAlert[] Scan()=>RegistrationRules.Evaluate(ix.Freeze(t.AddDays(100)),facts,policy);
        for(int i=0;i<50;i++) Add($"X-{i}","Maintenance "+i,"TBD","N/A","-");
        check(Scan().Length==0,"Batch, same group, short boilerplate and placeholders are harmless");
        const string description="Reject an expired image reference before updating the composite.";
        Add("APP-1","Verify image",description,"REQ-1","G-1");
        Add("OPS-2"," VERIFY  image ",description.ToUpperInvariant(),"REQ-1","G-1",7);
        Add("SEC-3","Verify image",description,"REQ-1","G-1",visible:false);
        check(Scan().Single() is {Code:"DUPLICATE_CANDIDATE",ItemIds:["APP-1","OPS-2"],Evidence.Length:4},
            "Duplicate wins over overlapping signals and excludes hidden items");
        Add("API-4","Check reference expiry",description);
        check(Scan().Any(x=>x.Code=="REPEATED_DESCRIPTION" && x.ItemIds.Length==3),"Copied description with another title");
        Add("WEB-5","Mosaic rendering - Frontend");
        Add("API-6","Mosaic rendering - Backend");
        Add("DB-7","Mosaic rendering - Database");
        Add("DB-8","Mosaic rendering - API",day:8);
        check(Scan().Any(x=>x.Code=="RELATED_ITEMS" && x.ItemIds.SequenceEqual(new[]{"API-6","DB-7","WEB-5"})),
            "Component titles group across projects within the window");
        Add("A","Tile alignment Part 1");
        Add("B","Tile alignment Part 2");
        Add("C","Read pixels",origin:"REQ-9");
        Add("D","Queue message",origin:"REQ-9",day:40);
        Add("E","Store image",origin:"REQ-9",day:80);
        var report=await new AnalysisPipeline().AnalyzeAsync(ix.Freeze(t.AddDays(100)),null,facts,policy:policy);
        check(report.RegistrationAlerts.Any(x=>x.ItemIds.SequenceEqual(new[]{"A","B"})) &&
            report.RegistrationAlerts.Any(x=>x.ItemIds.SequenceEqual(new[]{"C","D","E"})),
            "No-model pipeline reports numbered parts and shared requests");
        check(report.RegistrationAlerts.Length==5 && report.RuleAlerts.Length==0,
            "Registration alerts are independent of effort and import volume");
        Add("S1","Align mosaic tiles");
        Add("S2"," ALIGN mosaic  tiles ","",day:7);
        Add("S3","Align mosaic tiles",day:16);
        Add("S4","Align mosaic tiles",visible:false);
        var local=await new AnalysisPipeline().AnalyzeAsync(ix.Freeze(t.AddDays(100)),null,facts,policy:policy);
        check(local.RegistrationAlerts.Single(x=>x.Code=="POSSIBLE_DUPLICATE").ItemIds
            .SequenceEqual(new[]{"S1","S2"}),"Sparse duplicates stay visible within the permitted window");
        const string template="Please fill in the following fields before submitting this work item.";
        Add("T1","Align frames",template);
        Add("T2","Calibrate lens",template);
        for (int i=0;i<5;i++) Add("T-"+i,"Sample "+i,"A default paragraph shared by unrelated measurements.");
        check(!Scan().Any(x=>x.ItemIds.Any(id=>id.StartsWith("T"))),"Ignore template instructions and common text");
    }
}
