using System.Text;
using System.Text.RegularExpressions;

namespace AntiFragmentation;

public sealed record RegistrationAlert(string Code,string[] ItemIds,string[] Evidence,
    DateTimeOffset First,DateTimeOffset Last);

public static class RegistrationRules
{
    private static readonly Regex Spaces=new(@"\s+",RegexOptions.NonBacktracking);
    private static readonly Regex Suffix=new(
        @"^(.+?)(?:\s*[-–—:/|]\s*|\s+)((?:part|phase|step)\s*#?\d+|frontend|front end|backend|back end|database|api|ui|db)$",
        RegexOptions.NonBacktracking);
    private static string Clean(string value) =>
        Spaces.Replace(value.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant()," ");
    internal static (string Stem,string Variant,bool Numbered)? Component(string title)
    {
        var m=Suffix.Match(Clean(title));
        if (!m.Success || m.Groups[1].Value.Count(char.IsLetterOrDigit)<8) return null;
        var variant=m.Groups[2].Value.Replace(" ","").Replace("#","");
        return (m.Groups[1].Value,variant=="db"?"database":variant,char.IsDigit(variant[^1]));
    }
    private static bool IsTemplate(string body) =>
        body.Contains("fill in the following") || body.Contains("complete the following fields") ||
        body.Contains("replace this text") || body.Contains("请填写以下") ||
        body.Contains("{{") && body.Contains("}}");

    private sealed record Row(string Id,DateTimeOffset At,string Title,string Body);
    private sealed record Hit(Row Row,string Variant);

    public static RegistrationAlert[] Evaluate(IndexView view,IReadOnlyDictionary<string,Context> facts,
        ReviewPolicy policy,CancellationToken ct=default)
    {
        policy.Validate();
        var buckets=new Dictionary<(string Kind,string Key),List<Hit>>();
        foreach (var (id,item) in view.Items)
        {
            ct.ThrowIfCancellationRequested();
            var row=new Row(id,item.Value.Created,Clean(item.Value.Title),Clean(item.Value.Body));
            void Add(string kind,string? key,string variant="")
            {
                if (EffortRules.Reference(key) is not string valid) return;
                if (!buckets.TryGetValue((kind,valid),out var hits)) buckets[(kind,valid)]=hits=[];
                hits.Add(new(row,variant));
            }
            if (facts.TryGetValue(id,out var fact))
            {
                Add("Origin",fact.Origin);
                Add("Parent",fact.Parent);
            }
            var template=IsTemplate(row.Body);
            if (row.Title.Length>0 && !template && row.Body.Length>=12 && EffortRules.Reference(row.Title)!=null)
                Add("Exact",System.Text.Json.JsonSerializer.Serialize(new[]{row.Title,row.Body}));
            if ((template || row.Body.Length<12) && row.Title.Count(char.IsLetterOrDigit)>=6 &&
                EffortRules.Reference(row.Title)!=null && row.Title is not ("maintenance" or "update" or "untitled"))
                Add("Sparse",row.Title);
            if (!template && row.Body.Length>=40 && row.Body.Count(char.IsLetterOrDigit)>=24)
                Add("Description",row.Body);
            if (Component(row.Title) is {} part) Add("Title",part.Stem,part.Variant);
        }
        var result=new Dictionary<string,RegistrationAlert>(StringComparer.Ordinal);
        foreach (var ((kind,key),hits) in buckets)
        {
            ct.ThrowIfCancellationRequested();
            if (hits.Count<2) continue;
            // A common paragraph under many different titles is weak evidence.
            if (kind=="Description" && hits.Select(x=>x.Row.Title).Distinct().Take(5).Count()==5) continue;
            var sorted=hits.OrderBy(h=>h.Row.At).ThenBy(h=>h.Row.Id,StringComparer.Ordinal).ToArray();
            var span=TimeSpan.FromDays(kind is "Origin" or "Parent" ? policy.LinkedDays : policy.OutcomeDays);
            int left=0;
            for(int right=0;right<sorted.Length;right++)
            {
                while(sorted[right].Row.At-sorted[left].Row.At>span) left++;
                if (left==right || right+1<sorted.Length && sorted[right+1].Row.At-sorted[left].Row.At<=span) continue;
                var window=sorted[left..(right+1)];
                if (kind=="Title" && window.All(h=>h.Variant==window[0].Variant)) continue;
                string[] ids=window.Select(h=>h.Row.Id).Order(StringComparer.Ordinal).ToArray();
                var identity=Proposals.CaseKey(ids);
                string reason=kind switch {
                    "Sparse"=>"Matching title with limited detail. Verify independently",
                    "Exact"=>"Same normalized title and description",
                    "Description"=>"Same normalized description",
                    "Title"=>"Shared title with different parts or components",
                    _=>kind+" = "+key
                };
                var code=kind switch {
                    "Exact"=>"DUPLICATE_CANDIDATE",
                    "Sparse"=>"POSSIBLE_DUPLICATE",
                    "Description"=>"REPEATED_DESCRIPTION",
                    _=>"RELATED_ITEMS"
                };
                if (result.TryGetValue(identity,out var previous))
                {
                    if (previous.Code=="DUPLICATE_CANDIDATE" ||
                        (previous.Code is "REPEATED_DESCRIPTION" or "POSSIBLE_DUPLICATE") && code=="RELATED_ITEMS") code=previous.Code;
                }
                result[identity]=new(code,ids,[..(previous?.Evidence??[]),reason],sorted[left].Row.At,sorted[right].Row.At);
            }
        }
        return result.OrderBy(p=>p.Key,StringComparer.Ordinal)
            .Select(p=>p.Value with {Evidence=p.Value.Evidence.Order(StringComparer.Ordinal).ToArray()}).ToArray();
    }
}
