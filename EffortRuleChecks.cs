using AntiFragmentation;

internal static class EffortRuleChecks
{
    private sealed class Offline : IIntentModel
    {
        public string Version=>"offline";
        public Task<string> AnalyzeAsync(string version,IReadOnlyList<Fragment> rows,CancellationToken ct)
            => throw new TimeoutException();
    }

    public static async Task Run(Action<bool,string> check)
    {
        var start=DateTimeOffset.UnixEpoch;
        var index=new IncrementalIndex("sample",1);
        var facts=new Dictionary<string,Context>();
        void Add(string key,string title,decimal? md,decimal? actual=null,string? origin=null,
            int day=0,bool rollup=false,bool visible=true)
        {
            index.Apply(new(new(key,key.Split('-')[0],start.AddDays(day),title),1,visible));
            facts.Add(key,new(EstimateMd:md,ActualMd:actual,Origin:origin,IsRollup:rollup));
        }
        var policy=new ReviewPolicy(ThresholdMd:10);
        var now=start.AddDays(90);
        Add("APP-101","Replace a broken lens",15);
        var view=index.Freeze(now);
        var single=await new AnalysisPipeline().AnalyzeAsync(view,new Offline(),facts,policy:policy);
        check(single.Findings.Length==0 && single.Pending>0 &&
            single.RuleAlerts.Single() is {Code:"MD_ESTIMATE_OVER",ExcessMd:5},"Single item survives model timeout without a group");
        Add("OPS-102","Retry notification delivery",4,12);
        Add("WEB-103","Change image format",6,2,"REQ-4",1);
        Add("API-104","Validate tile dimensions",5,3,"REQ-4",8);
        Add("DB-105","Archive old frames",3,2,"REQ-4",9);
        Add("QA-106","Retest updated renderer",null,null,"REQ-4",7);
        Add("G-107","Parent estimate",9,null,"REQ-4",7,true);
        Add("SEC-108","Hidden issue",99,99,"REQ-4",7,visible:false);
        Add("X-109","Align tiles",10,10);
        Add("Y-110","Fix pixel index",7,null,"N/A");
        Add("Z-111","Correct exposure",6,null,"N/A");
        Add("OPS-112","Rotate certificate",1,null,"x");
        Add("OPS-113","Update scheduler",10,null,"x",8);
        Add("BAD-114","Invalid import",-2,-3,"REQ-4",7);
        view=index.Freeze(now);
        var report=await new AnalysisPipeline().AnalyzeAsync(view,null,facts,policy:policy);
        var alerts=report.RuleAlerts;
        check(alerts.Single(a=>a.Code=="MD_ACTUAL_OVER") is {ExcessMd:2,ItemIds:["OPS-102"]},"Actual work can exceed policy independently");
        check(alerts.Single(a=>a.Code.EndsWith("COMBINED_OVER")) is
            {KnownMd:11,Origin:"REQ-4",ItemIds:["WEB-103","API-104"]},"Inclusive rolling peak excludes parent, invalid, hidden and later work");
        check(alerts.Single(a=>a.Code=="MD_ESTIMATE_MISSING").ItemIds.Single()=="QA-106" &&
            alerts.Count(a=>a.Code.EndsWith("INVALID"))==2,"Missing and invalid data stay visible");
        check(alerts.Length==6 && !report.Findings.Any(f=>f.Proposal.Members.Contains("Y-110")),
            "Equality, placeholders and unrelated issues create no overage");
        check(EffortRules.Evaluate(view,facts,new()).Any(a=>a.Code=="MD_LIMIT_UNSET"),"Missing policy cannot silently pass");
        check(!EffortRules.Evaluate(view,facts,policy with {EffortWindowDays=6}).Any(a=>a.Code.EndsWith("COMBINED_OVER")),
            "Shorter window separates the contributions");
        facts["WEB-103"]=facts["WEB-103"] with {ActualMd=9};
        check(EffortRules.Evaluate(view,facts,policy).Single(a=>a.Code=="MD_ACTUAL_COMBINED_OVER").KnownMd==12,
            "Actual and estimated totals use separate windows");
        var sample=new IncrementalIndex("sample",1);
        var group=new Dictionary<string,Context>();
        foreach (var id in new[]{"A","B","C","D","E"})
        {
            sample.Apply(new(new(id,id,start.AddDays(id=="B"?7:id=="C"?8:0),"Frame "+id),1,id!="E"));
            group[id]=new(Parent:"G",EstimateMd:(id=="C"?1:6),ActualMd:2,IsRollup:(id=="D"));
        }
        var snapshot=sample.Freeze(now);
        var tentative=EffortRules.Evaluate(snapshot,group,policy);
        check(tentative.Single() is {Code:"MD_ESTIMATE_POTENTIAL_OVER",KnownMd:12,Parent:"G",Origin:null,
            ItemIds:["A","B"]},"Parent-only peak is advisory and excludes hidden records and rollups");
        check(EffortRules.Evaluate(snapshot,group,policy with {EffortWindowDays=6}).Length==0,
            "Parent peak respects the configured window");
        foreach(var id in group.Keys.ToArray()) group[id]=group[id] with {Origin="R"};
        check(EffortRules.Evaluate(snapshot,group,policy).Single().Code=="MD_ESTIMATE_COMBINED_OVER",
            "A shared origin avoids redundant parent warnings");
    }
}
