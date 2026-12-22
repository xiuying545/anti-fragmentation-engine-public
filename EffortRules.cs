namespace AntiFragmentation;

public sealed record EffortAlert(string Code,string[] ItemIds,decimal? KnownMd,
    decimal? LimitMd,string? Origin=null,DateTimeOffset? First=null,DateTimeOffset? Last=null,string? Parent=null)
{
    public decimal? ExcessMd => KnownMd>LimitMd ? KnownMd-LimitMd : null;
}

// Independent of text retrieval, model access, pair budget and ranking.
public static class EffortRules
{
    private sealed record Entry(string Id,DateTimeOffset Created,decimal Md);

    internal static string? Reference(string? raw) => Relationships.Canon(raw) switch
    {
        "" or "-" or "n/a" or "na" or "tbd" or "unknown" or "none" or "null" or "not applicable" => null,
        _ => raw!.Trim()
    };

    public static EffortAlert[] Evaluate(IndexView view,IReadOnlyDictionary<string,Context> facts,
        ReviewPolicy policy,CancellationToken ct=default)
    {
        policy.Validate();
        var alerts=new List<EffortAlert>();
        var limit=policy.ThresholdMd;
        if (limit==null) alerts.Add(new("MD_LIMIT_UNSET",[],null,null));
        var buckets=new Dictionary<(string Reference,string Metric,bool Tentative),List<Entry>>();
        foreach (var id in view.Items.Keys.Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            facts.TryGetValue(id,out var row);
            if (row?.EstimateMd==null && row?.IsRollup!=true)
                alerts.Add(new("MD_ESTIMATE_MISSING",[id],null,limit));
            Inspect("ESTIMATE",row?.EstimateMd);
            Inspect("ACTUAL",row?.ActualMd);
            void Inspect(string metric,decimal? value)
            {
                if (value is not decimal md) return;
                if (md<0)
                {
                    alerts.Add(new($"MD_{metric}_INVALID",[id],md,limit));
                    return;
                }
                if (limit==null) return;
                if (md>limit) alerts.Add(new($"MD_{metric}_OVER",[id],md,limit));
                if (md==0 || row!.IsRollup) return;
                void Include(string? reference,bool tentative)
                {
                    if (Reference(reference) is not string valid) return;
                    var key=(valid,metric,tentative);
                    if (!buckets.TryGetValue(key,out var entries)) buckets[key]=entries=[];
                    entries.Add(new(id,view.Items[id].Value.Created,md));
                }
                Include(row.Origin,false);
                Include(row.Parent,true);
            }
        }
        // Peak rolling window per original request and metric. Never sum estimated and actual MD.
        var span=TimeSpan.FromDays(policy.EffortWindowDays);
        foreach (var (key,entries) in buckets)
        {
            ct.ThrowIfCancellationRequested();
            if (entries.Count<2) continue;
            var ordered=entries.OrderBy(x=>x.Created).ToArray();
            int left=0,start=0,end=0;
            decimal sum=0,peak=0;
            for(int right=0;right<ordered.Length;right++)
            {
                while (ordered[right].Created-ordered[left].Created>span) sum-=ordered[left++].Md;
                sum+=ordered[right].Md;
                if (left<right && sum>peak) (peak,start,end)=(sum,left,right);
            }
            if (peak<=limit) continue;
            var members=ordered[start..(end+1)].Select(x=>x.Id).ToArray();
            if (key.Tentative)
            {
                // Distinct known origins can be independent. Only flag incomplete attribution.
                if (members.Any(id=>Reference(facts[id].Origin)==null))
                    alerts.Add(new($"MD_{key.Metric}_POTENTIAL_OVER",members,peak,limit,
                        First:ordered[start].Created,Last:ordered[end].Created,Parent:key.Reference));
            }
            else
                alerts.Add(new($"MD_{key.Metric}_COMBINED_OVER",
                    members,peak,limit,key.Reference,
                    ordered[start].Created,ordered[end].Created));
        }
        return alerts.ToArray();
    }
}
