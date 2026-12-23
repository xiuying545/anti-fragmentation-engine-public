using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AntiFragmentation;

public record Cue(string Id,string Kind,string Field,int Weight,string[] Terms);
public record ScreeningConfig(string Version,int Minimum,int LinkMinimum,int Neighbors,int BatchFragments,
    int Parent,int Reference,int Dependency,int Capability,int Component,int Part,int Recent,Cue[] Rules)
{
    public static ScreeningConfig Load(string? path=null) =>
        JsonSerializer.Deserialize<ScreeningConfig>(File.ReadAllText(path??Path.Combine(AppContext.BaseDirectory,"screening.json")),
            new JsonSerializerOptions {UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow})
        ?? throw new InvalidDataException("Empty configuration");
}

public record CueHit(string Rule,string Field,string Term,string Kind,int Weight);
public record Route(string Id,long Revision,string Kind,string Action,CueHit[] Hits,string[] Reasons);
public record PairScore(string A,string B,int Score,bool Eligible,string[] Reasons);
public record ScreeningResult(string Version,Route[] Routes,PairScore[] Pairs,string[] LimitedIds);
public record Correction(string Version,string Id,long Revision,string CorrectedKind);
public record CueStats(string Rule,int Reviewed,int Disagreed)
{
    public decimal DisagreementRate => (decimal)Disagreed/Reviewed;
}

internal sealed class Screening
{
    private readonly ScreeningConfig c;
    private readonly (Cue Rule,Regex Pattern)[] patterns;
    private static readonly string[] Kinds=["Repair","Enhancement","Feature","Maintenance","Configuration"];
    private static string Normalize(string s)=>Regex.Replace(s.Normalize(NormalizationForm.FormKC).ToLowerInvariant(),@"\s+"," ").Trim();
    public Screening(ScreeningConfig config)
    {
        c=config;
        var weights=new[]{c.Parent,c.Reference,c.Dependency,c.Capability,c.Component,c.Part,c.Recent};
        if (string.IsNullOrWhiteSpace(c.Version) || c.Minimum<=0 || c.LinkMinimum<=c.Recent ||
            c.Neighbors is <1 or >100 || c.BatchFragments is <1 or >100 ||
            weights.Any(x=>x is <0 or >1000) || c.Rules is not {Length:>0 and <=256} ||
            c.Rules.Any(r=>r==null || !Kinds.Contains(r.Kind) || string.IsNullOrWhiteSpace(r.Id) ||
                r.Weight is <1 or >1000 || r.Field is not ("title" or "body" or "any") ||
                r.Terms is not {Length:>0} || r.Terms.Any(string.IsNullOrWhiteSpace)) ||
            c.Rules.DistinctBy(r=>r.Id).Count()!=c.Rules.Length)
            throw new InvalidDataException("Invalid screening settings");
        patterns=c.Rules.Select(r=>(r,new Regex(string.Join("|",r.Terms.Select(t=>{
            var term=Normalize(t);
            return term.All(ch=>ch<128)?@"\b"+Regex.Escape(term)+@"\b":Regex.Escape(term);
        })),RegexOptions.NonBacktracking|RegexOptions.CultureInvariant))).ToArray();
    }

    public ScreeningResult Run(IndexView view,IReadOnlyDictionary<string,Context> facts,Link[] links,
        ReviewPolicy policy,EffortAlert[] alerts,RegistrationAlert[] registrations,
        IReadOnlySet<string>? requested,CancellationToken ct)
    {
        var rows=view.Items.Values.OrderBy(x=>x.Value.Created).ThenBy(x=>x.Value.Id,StringComparer.Ordinal).ToArray();
        var indexed=new Dictionary<(string,string),Queue<string>>();
        var scores=new Dictionary<(string,string),Dictionary<string,int>>();
        var limited=new HashSet<string>();
        var blocked=links.Where(l=>l.Contradiction).Select(l=>Relationships.Pair(l.From,l.To)).ToHashSet();
        void Add(string a,string b,string signal,int weight,int days)
        {
            if (a==b || weight==0 || !view.Items.ContainsKey(a) || !view.Items.ContainsKey(b)) return;
            var key=Relationships.Pair(a,b);
            var gap=(view.Items[a].Value.Created-view.Items[b].Value.Created).Duration().TotalDays;
            if (blocked.Contains(key) || gap>days) return;
            if (!scores.TryGetValue(key,out var set)) scores[key]=set=new();
            set[signal]=weight;
            if (gap<=policy.ConcentrationDays && c.Recent>0) set["recent"]=c.Recent;
        }
        foreach (var l in links) if (!l.Contradiction) Add(l.From,l.To,"dependency",c.Dependency,policy.LinkedDays);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var item=row.Value;
            var f=facts.GetValueOrDefault(item.Id);
            void Index(string signal,string? value,int weight,int days,string? variant=null)
            {
                if (EffortRules.Reference(value) is not string key || weight==0) return;
                if (!indexed.TryGetValue((signal,key),out var q)) indexed[(signal,key)]=q=new();
                while(q.Count>0 && (item.Created-view.Items[q.Peek()].Value.Created).TotalDays>days) q.Dequeue();
                foreach(var other in q)
                    if (variant==null || RegistrationRules.Component(view.Items[other].Value.Title)?.Variant!=variant)
                        Add(other,item.Id,signal,weight,days);
                if (q.Count>=c.Neighbors) { limited.Add(q.Dequeue()); limited.Add(item.Id); }
                q.Enqueue(item.Id);
            }
            Index("parent",f?.Parent,c.Parent,policy.LinkedDays);
            Index("reference",f?.Origin,c.Reference,policy.LinkedDays);
            Index("acceptance",f?.AcceptanceRef,c.Reference,policy.LinkedDays);
            Index("capability",f?.Capability,c.Capability,policy.OutcomeDays);
            if (RegistrationRules.Component(item.Title) is {} part)
                Index(part.Numbered?"part":"component",part.Stem,part.Numbered?c.Part:c.Component,policy.OutcomeDays,part.Variant);
        }
        var pairs=scores.Select(x=>new PairScore(x.Key.Item1,x.Key.Item2,x.Value.Values.Sum(),x.Value.Values.Sum()>=c.LinkMinimum,
            x.Value.Keys.Order(StringComparer.Ordinal).ToArray())).OrderByDescending(x=>x.Score)
            .ThenBy(x=>x.A,StringComparer.Ordinal).ThenBy(x=>x.B,StringComparer.Ordinal).ToArray();
        var related=pairs.Where(p=>p.Eligible).SelectMany(p=>new[]{p.A,p.B}).ToHashSet();
        var reasons=alerts.SelectMany(a=>a.ItemIds.Select(id=>(id,a.Code)))
            .Concat(registrations.SelectMany(a=>a.ItemIds.Select(id=>(id,a.Code)))).ToLookup(x=>x.id,x=>x.Code);
        var routes=new List<Route>();
        foreach(var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var item=row.Value;
            var id=item.Id;
            var title=Normalize(item.Title);
            var body=Normalize(item.Body);
            var hits=new List<CueHit>();
            foreach(var (rule,pattern) in patterns)
            {
                var match=rule.Field=="body"?System.Text.RegularExpressions.Match.Empty:pattern.Match(title);
                var field="title";
                if (!match.Success && rule.Field!="title") {match=pattern.Match(body);field="body";}
                if (match.Success) hits.Add(new(rule.Id,field,match.Value,rule.Kind,rule.Weight));
            }
            var kinds=hits.GroupBy(h=>h.Kind).Where(g=>g.Sum(h=>h.Weight)>=c.Minimum)
                .OrderByDescending(g=>g.Sum(h=>h.Weight)).Select(g=>g.Key).ToArray();
            var conflict=(kinds.Contains("Repair") || facts.GetValueOrDefault(id)?.DeclaredRepair==true)
                && (kinds.Contains("Feature") || kinds.Contains("Enhancement"));
            var kind=conflict?"Mixed":kinds.FirstOrDefault()??"Uncertain";
            var why=reasons[id].Distinct().ToList();
            if (conflict) why.Add("CLASSIFICATION_CONFLICT");
            if (limited.Contains(id)) why.Add("LIMITED_NEIGHBORS");
            if (related.Contains(id)) why.Add("RELATED_SCORE");
            if (requested?.Contains(id)==true) why.Add("MANUAL");
            var uncertainRisk=kind=="Uncertain" && (why.Contains("POSSIBLE_DUPLICATE") ||
                why.Any(x=>x.EndsWith("_POTENTIAL_OVER",StringComparison.Ordinal)));
            var action=why.Contains("MANUAL")?"Deep":related.Contains(id)?"Group":conflict || uncertainRisk?"Batch":
                why.Count>0?"Review":kind is "Repair" or "Maintenance"?"Low":"Local";
            routes.Add(new(id,row.Revision,kind,action,hits.ToArray(),why.ToArray()));
        }
        return new(c.Version,routes.ToArray(),pairs,limited.Order(StringComparer.Ordinal).ToArray());
    }

    internal static CueStats[] Feedback(ScreeningResult report,IEnumerable<Correction> corrections)
    {
        var labels=corrections.Where(x=>x.Version==report.Version && Kinds.Contains(x.CorrectedKind))
            .GroupBy(x=>(x.Id,x.Revision)).ToDictionary(g=>g.Key,g=>g.Last().CorrectedKind);
        return report.Routes.Where(r=>labels.ContainsKey((r.Id,r.Revision)))
            .SelectMany(r=>r.Hits.Select(h=>(h.Rule,Wrong:h.Kind!=labels[(r.Id,r.Revision)])))
            .GroupBy(x=>x.Rule).Select(g=>new CueStats(g.Key,g.Count(),g.Count(x=>x.Wrong))).ToArray();
    }
}
