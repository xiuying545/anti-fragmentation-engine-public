using System.Text.Json;

namespace AntiFragmentation;

public enum Resolution { Accept, Split, Dismiss, RequestEvidence }
public sealed record Decision(string Actor,string Reason,Resolution Action,DateTimeOffset At);
public sealed record Review(string Key,int Version,DateTimeOffset Created,Finding Evidence,Decision? Decision);

// A separate store per access partition. The host provides trusted identity and permissions.
public sealed class ReviewStore(string file)
{
    private readonly LocalState<List<Review>> store = new(file);

    private static string Identity(Review row) => Proposals.CaseKey(row.Evidence.Proposal.Members);
    private static Finding Normalize(Finding f,string key) => f with {Proposal=f.Proposal with {Key=key}};

    public Review Upsert(Finding finding,DateTimeOffset now) => store.Access(rows =>
    {
        var key = Proposals.CaseKey(finding.Proposal.Members);
        finding=Normalize(finding,key);
        var versions=rows.Where(r=>Identity(r)==key).ToArray();
        var latest=versions.LastOrDefault();
        if (latest != null && JsonSerializer.Serialize(Normalize(latest.Evidence,key))==JsonSerializer.Serialize(finding))
            return latest;
        if (versions.Any(v => finding.Members.Any(m => v.Evidence.Members.Any(
            old => old.Id==m.Id && old.Revision>m.Revision))))
            throw new InvalidOperationException("Stale input.");
        var next = new Review(key,checked((versions.Max(v=>(int?)v.Version) ?? 0)+1),now,finding,null);
        rows.Add(next);
        return next;
    });

    public Review[] List(DateTimeOffset start,DateTimeOffset end,IReadOnlySet<string> seeds,
        Func<string,bool> canRead,bool history=false) => store.Access(rows =>
    {
        var scope = history ? rows.AsEnumerable() : rows.GroupBy(Identity).Select(g=>g.Last());
        return scope.Where(r => r.Created>=start && r.Created<end &&
            (history || r.Decision is null || r.Decision.Action==Resolution.RequestEvidence) &&
            r.Evidence.Proposal.Members.Any(seeds.Contains) &&
            r.Evidence.Proposal.Members.All(canRead)).ToArray();
    },false);

    public Review Record(string key,int expectedVersion,Decision decision,Func<string,bool> canDecide)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.Reason);
        if (!Enum.IsDefined(decision.Action)) throw new ArgumentOutOfRangeException(nameof(decision));
        return store.Access(rows =>
        {
            int i = rows.FindLastIndex(r=>r.Key==key);
            if (i<0 || !rows[i].Evidence.Proposal.Members.All(canDecide)) throw new UnauthorizedAccessException();
            var r = rows[i];
            var identity=Identity(r);
            if (rows.Skip(i+1).Any(next=>Identity(next)==identity))
                throw new InvalidOperationException("Superseded review.");
            if (r.Version!=expectedVersion || r.Decision is { Action: not Resolution.RequestEvidence })
                throw new InvalidOperationException("Refresh the review.");
            if (r.Decision is { } pending)
            {
                if (decision.At<pending.At || decision.Action==Resolution.RequestEvidence)
                    throw new InvalidOperationException("Resolve the outstanding evidence request.");
                // Preserve the original request and its timestamp for audit.
                var resolved=r with {Version=checked(r.Version+1),Created=decision.At,Decision=decision};
                rows.Add(resolved);
                return resolved;
            }
            if (decision.Action==Resolution.RequestEvidence)
            {
                var request=r with {Version=checked(r.Version+1),Created=decision.At,Decision=decision};
                rows.Add(request);
                return request;
            }
            return rows[i] = r with { Decision=decision };
        });
    }

    // Build a transient snapshot for one authorized audience. Never persist it with a finding.
    public ReviewHistory History(DateTimeOffset asOf,Func<string,bool> canRead) => store.Access(rows=>
        new ReviewHistory(rows.Where(r=>r.Created<=asOf).GroupBy(Identity)
            .Select(g=>g.Last())
            .Where(r=>r.Decision is {Action:Resolution.Accept or Resolution.Dismiss} d &&
                d.At<=asOf && r.Evidence.Proposal.Members.All(canRead)).ToArray()),false);

    public HashSet<string> ProtectedIds() => store.Access(rows=>rows.SelectMany(
        r=>r.Evidence.Proposal.Members).ToHashSet(StringComparer.Ordinal),false);
}
