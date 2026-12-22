namespace AntiFragmentation;

public enum DataClass { Temporary, Feature, Review }
public sealed record Expiry(string Key,DataClass Kind,DateTimeOffset LastUsed,
    bool Hold=false,bool Open=false,DateTimeOffset? LeasedUntil=null);
public sealed record SweepResult(string[] Eligible,int Removed);

public static class RetentionJob
{
    // Caller supplies a transactional callback that rechecks protection and revision.
    public static SweepResult Sweep(IEnumerable<Expiry> rows,DateTimeOffset now,
        IReadOnlyDictionary<DataClass,TimeSpan> policy,IReadOnlySet<string> protectedIds,
        bool dryRun=true,int limit=500,Func<Expiry,bool>? tryRemove=null)
    {
        if (limit<1 || policy.Values.Any(x=>x<=TimeSpan.Zero)) throw new ArgumentOutOfRangeException();
        if (!dryRun && tryRemove==null) throw new ArgumentNullException(nameof(tryRemove));
        var eligible = rows.Where(r=>!r.Open && !r.Hold && !(r.LeasedUntil>now) &&
            !protectedIds.Contains(r.Key) && policy.TryGetValue(r.Kind,out var age) && now-r.LastUsed>=age)
            .DistinctBy(r=>(r.Kind,r.Key)).Take(limit).ToArray();
        return new(eligible.Select(r=>r.Key).ToArray(),dryRun ? 0 : eligible.Count(tryRemove!));
    }
}

public sealed record Observation(string Id,string Team,bool Proposed,bool? Confirmed,
    bool Truncated,double LatencyMs,decimal Cost);
public sealed record Quality(int Reviewed,int Confirmed,int Unlabelled,int KnownPairs,int MissedPairs,
    int Truncated,double? MeanMs,decimal TotalCost)
{
    public double? Precision => Reviewed==0 ? null : (double)Confirmed/Reviewed;
    public double? KnownPairRecall => KnownPairs==0 ? null : (double)(KnownPairs-MissedPairs)/KnownPairs;
}

public static class QualityReport
{
    public static Observation[] Sample(IEnumerable<Observation> source,int perStratum,int seed)
    {
        if (perStratum<=0) throw new ArgumentOutOfRangeException(nameof(perStratum));
        var rng = new Random(seed);
        return source.OrderBy(x=>x.Id,StringComparer.Ordinal).GroupBy(x=>(x.Team,x.Proposed))
            .SelectMany(g=>g.OrderBy(_=>rng.Next()).Take(perStratum)).ToArray();
    }

    public static Quality Measure(IEnumerable<Observation> source,
        IEnumerable<(string A,string B)> known,IEnumerable<(string A,string B)> detected)
    {
        var rows = source.ToArray();
        var labels = known.Select(x=>Relationships.Pair(x.A,x.B)).ToHashSet();
        var hits = detected.Select(x=>Relationships.Pair(x.A,x.B)).ToHashSet();
        return new(rows.Count(x=>x.Proposed && x.Confirmed.HasValue),
            rows.Count(x=>x.Proposed && x.Confirmed==true),rows.Count(x=>x.Confirmed==null),
            labels.Count,labels.Count(p=>!hits.Contains(p)),rows.Count(x=>x.Truncated),
            rows.Length==0 ? null : rows.Average(x=>x.LatencyMs),rows.Sum(x=>x.Cost));
    }
}
