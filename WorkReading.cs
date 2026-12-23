using System.Text.RegularExpressions;

namespace AntiFragmentation;

public sealed record Passage(int Number,string Field,int Offset,string Text,string Role);
public sealed record ChangeDelta(string Kind,int Sentence,string Quote,bool NeedsConfirmation=false);
public sealed record WorkReading(string TitleKind,string BodyKind,string? DeclaredKind,
    Passage[] Evidence,ChangeDelta[] Changes,string? Question);

internal sealed partial class Screening
{
    // Offsets are into the original field (UTF-16). Never cite normalized text.
    private static readonly Regex Breaks=new(
        @"[\r\n。！？；;]+|[.!?](?=\s|$)|[,，]\s*|\b(?:but|however|and also|and(?=\s+(?:add|introduce|restore|extend|fix)\b))\s+|另外|同时",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Excluded=new(
        @"\b(?:out of scope|cancelled|canceled|withdrawn|for reference only|future enhancement only|no longer required|do not add|not requested|no new|not a new|no additional|not required|not planned)\b|无需新增|不需要新增|不在范围|已取消|仅供参考",
        RegexOptions.CultureInvariant);
    private static readonly Regex Creation=new(
        @"\b(?:add|enable|implement|introduce|create|allow|support|extend|require|requested|needs?)\b|新增|增加|开放|要求",
        RegexOptions.CultureInvariant);

    private static IEnumerable<Passage> Split(Item item)
    {
        int number=0;
        foreach(var (field,raw) in new[]{("title",item.Title),("body",item.Body)})
        {
            int start=0;
            foreach(var m in Breaks.Matches(raw).Cast<System.Text.RegularExpressions.Match>().Append(null!))
            {
                int end=m?.Index??raw.Length;
                while(start<end && char.IsWhiteSpace(raw[start])) start++;
                while(end>start && char.IsWhiteSpace(raw[end-1])) end--;
                if(end>start)
                {
                    var text=raw[start..end];
                    var t=Normalize(text);
                    string role=Excluded.IsMatch(t)?"Excluded":
                        t.StartsWith("expected")||t.StartsWith("预期")?"Expected":
                        t.StartsWith("actual")||t.StartsWith("currently")||t.StartsWith("目前")?"Current":
                        t.StartsWith("previously")||t.StartsWith("之前")?"Prior":
                        Creation.IsMatch(t)?"Requested":"Observation";
                    yield return new(++number,field,start,text,role);
                }
                if(m!=null) start=m.Index+m.Length;
            }
        }
    }

    private Route Read(VersionedItem row,Context? fact,List<string> why,CancellationToken ct)
    {
        var evidence=Split(row.Value).ToArray();
        var hits=new List<CueHit>();
        var changes=new List<ChangeDelta>();
        var titleKinds=new HashSet<string>();
        var bodyKinds=new HashSet<string>();
        bool weakRepair=false,hasScope=false,ambiguous=false,limitedBaseline=false;
        foreach(var p in evidence)
        {
            ct.ThrowIfCancellationRequested();
            if(p.Role=="Excluded") continue;
            var t=Normalize(p.Text);
            limitedBaseline|=p.Role=="Current" && t.Contains("only");
            var local=new List<CueHit>();
            foreach(var (rule,pattern) in patterns)
            {
                if(rule.Field!="any" && rule.Field!=p.Field) continue;
                var m=pattern.Match(t);
                if(!m.Success) continue;
                if(rule.Id=="scope" && !Creation.IsMatch(t) && !t.Contains("全员开放")) continue;
                local.Add(new(rule.Id,p.Field,m.Value,rule.Kind,rule.Weight));
            }
            hits.AddRange(local);
            bool Has(string key)=>local.Any(h=>h.Rule==key);
            weakRepair|=Has("restore");
            hasScope|=Has("scope")||Has("impact");
            var kinds=local.Where(h=>h.Kind!="Scope").GroupBy(h=>h.Kind)
                .Where(g=>g.Sum(h=>h.Weight)>=c.Minimum).Select(g=>g.Key).ToHashSet();
            if(p.Role=="Prior" && !Has("failure") && !Has("restore")) kinds.Clear();
            if(p.Role=="Expected") kinds.Clear();
            if(p.Role=="Requested" && limitedBaseline && !Has("failure") && !Has("restore"))
                kinds.Add("Enhancement");
            if(Has("restore") && (t.StartsWith("restore ",StringComparison.Ordinal) || t.StartsWith("恢复")))
                kinds.Add("Repair");
            if(Has("investigate")) kinds.Remove("Repair");
            if((t.Contains("error handling")||t.Contains("add validation")) && (Has("failure")||Has("restore")))
            {
                ambiguous=true;
                kinds.Remove("Feature");
            }
            if(Has("new") && Has("restore")) ambiguous=true;
            if(Has("new") && kinds.Contains("Enhancement") && !Has("scope")) kinds.Remove("Enhancement");
            if(kinds.Contains("Feature") && kinds.Contains("Enhancement") && Has("scope")) kinds.Remove("Feature");
            foreach(var k in kinds.Order(StringComparer.Ordinal))
            {
                (p.Field=="title"?titleKinds:bodyKinds).Add(k);
                changes.Add(new(k,p.Number,p.Text));
            }
        }

        static string Label(HashSet<string> k)=>k.Count switch {0=>"Uncertain",1=>k.First(),_=>"Mixed"};
        static bool Expands(HashSet<string> k)=>k.Contains("Feature")||k.Contains("Enhancement");
        var all=titleKinds.Union(bodyKinds).ToHashSet();
        bool hasBody=evidence.Any(p=>p.Field=="body");
        bool prior=hits.Any(h=>h.Rule=="prior") || evidence.Any(p=>p.Role=="Prior" && !Normalize(p.Text).Contains("never"));
        bool actual=evidence.Any(p=>p.Role=="Current");
        bool expected=evidence.Any(p=>p.Role=="Expected");
        bool correction=evidence.Any(p=>p.Role=="Excluded")&&Expands(all);
        // Changes remain traceable after a correction but cannot be treated as active by default.
        if(correction)
            changes=changes.Select(x=>x.Kind is "Feature" or "Enhancement"?x with {NeedsConfirmation=true}:x).ToList();
        if(prior && !Expands(all) && evidence.Any(p=>p.Role=="Prior" && Normalize(p.Text).Contains("only")) &&
            evidence.Any(p=>p.Role!="Prior" && (Normalize(p.Text).Contains("restore") || Normalize(p.Text).Contains("恢复"))))
            hasScope=true;
        var declaration=EffortRules.Reference(fact?.DeclaredKind);
        var declared=Kinds.FirstOrDefault(k=>string.Equals(k,declaration,StringComparison.OrdinalIgnoreCase))
            ?? (fact?.DeclaredRepair==true?"Repair":null);
        bool mismatch=((declared=="Repair" || fact?.DeclaredRepair==true || declared=="Maintenance")&&Expands(all))
            || (declared is "Feature" or "Enhancement" && all.Contains("Repair")&&!Expands(all));
        var conflict=Expands(titleKinds)&&bodyKinds.Contains("Repair") ||
            Expands(bodyKinds)&&(titleKinds.Contains("Repair")||titleKinds.Contains("Maintenance")||
            hits.Any(h=>h.Field=="title" && h.Rule=="restore"));
        bool mixed=Expands(all)&&(all.Contains("Repair")||weakRepair);
        if(conflict) why.Add("TITLE_BODY_CONFLICT");
        if(mismatch) why.Add("DECLARATION_CONFLICT");
        if(mixed||conflict||mismatch) why.Add("CLASSIFICATION_CONFLICT");
        if(hasScope) why.Add("VERIFY_SCOPE");
        if(correction) why.Add("CHECK_WITHDRAWAL");
        if(ambiguous) why.Add("AMBIGUOUS_CHANGE");
        if(!hasBody) why.Add("TITLE_ONLY");
        var kind=correction || ambiguous&&!mixed || expected&&actual&&!prior&&!Expands(all)?"Uncertain":mixed?"Mixed":Label(all);
        if(kind=="Uncertain") why.Add("INSUFFICIENT_EVIDENCE");
        var question=correction?"Which changes are still in scope?":
            hasScope?"Was the same capability available to these users under the same conditions?":
            mismatch||conflict||mixed||ambiguous||kind=="Uncertain"?"What was supported before this request?":null;
        var needsModel=ambiguous || mixed || hasBody&&(conflict||correction||hasScope||
            mismatch&&bodyKinds.Count==0||kind=="Uncertain"&&(why.Contains("POSSIBLE_DUPLICATE")||
            why.Any(x=>x.EndsWith("_POTENTIAL_OVER",StringComparison.Ordinal))));
        var action=why.Contains("MANUAL")?"Deep":why.Contains("RELATED_SCORE")?"Group":
            needsModel?"Batch":why.Any(x=>x!="TITLE_ONLY"&&x!="INSUFFICIENT_EVIDENCE")?"Review":
            kind=="Uncertain"?"Clarify":!hasBody?"Provisional":
            kind=="Maintenance" || kind=="Repair" && prior?"Low":"Local";
        return new(row.Value.Id,row.Revision,kind,action,hits.ToArray(),why.ToArray())
        {
            Reading=new(Label(titleKinds),Label(bodyKinds),declared,evidence,changes.ToArray(),question)
        };
    }
}
