using System.Text.Json;

namespace AntiFragmentation;

public sealed record Fragment(string Id,long Revision,string Field,int Offset,string Text,string? TitleContext=null);
public sealed record Hypothesis(string Id,[property: System.Text.Json.Serialization.JsonRequired] long Revision,string Field,[property: System.Text.Json.Serialization.JsonRequired] int Offset,string Quote,
    string? Action,string? Object,string? Outcome,[property: System.Text.Json.Serialization.JsonRequired] bool Uncertain,string? Alternative = null,string[]? Aliases=null,string? ChangeNature=null,
    string? Actor=null,string? Goal=null,string? Component=null);
public sealed record Discovery(Hypothesis[] Accepted,Fragment[] Pending,Fragment[] Rejected);

public interface IIntentModel
{
    string Version { get; }
    Task<string> AnalyzeAsync(string promptVersion,IReadOnlyList<Fragment> input,CancellationToken ct);
}

public static class BatchPlanner
{
    // Cost function must include per-fragment serialization and expected response cost.
    public static IEnumerable<Fragment[]> Pack(IndexView view, Func<Fragment,int> cost,
        int budget = 4096,int reserve = 512,int maxItems = 24,IReadOnlySet<string>? selected=null)
    {
        if (reserve < 0 || budget <= reserve || maxItems < 1) throw new ArgumentOutOfRangeException();
        int available = budget-reserve, remaining = available;
        var batch = new List<Fragment>();
        foreach (var row in view.Items.Values.Where(r=>selected==null || selected.Contains(r.Value.Id)).OrderBy(v => v.Value.Id,StringComparer.Ordinal))
        foreach (var (field,text) in new[]{("title",row.Value.Title),("body",row.Value.Body)})
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            for (int start=0;start<text.Length;)
            {
                int n = Math.Min(text.Length-start,16384);
                Fragment part;
                int size;
                while (true)
                {
                    if (start+n < text.Length && char.IsHighSurrogate(text[start+n-1])) n--;
                    if (n == 0) throw new ArgumentException("Fragment budget too small.");
                    var title = row.Value.Title;
                    int prefix = Math.Min(160,title.Length);
                    if (prefix>0 && char.IsHighSurrogate(title[prefix-1])) prefix--;
                    part = new(row.Value.Id,row.Revision,field,start,text.Substring(start,n),
                        field=="body" ? title[..prefix] : null);
                    if (cost(part)>available && part.TitleContext!=null)
                        part = part with { TitleContext=null };
                    size = cost(part);
                    if (size <= 0) throw new ArgumentException("Invalid cost.");
                    if (size <= available) break;
                    n /= 2;
                    if (n > 1)
                    {
                        int end = text.AsSpan(start,n).LastIndexOfAny(".!?。！？\n".AsSpan());
                        if (end >= n/2) n = end+1;
                    }
                }
                if (size > remaining || batch.Count == maxItems)
                {
                    yield return batch.ToArray();
                    batch.Clear();
                    remaining = available;
                }
                batch.Add(part);
                remaining -= size;
                start += n;
            }
        }
        if (batch.Count > 0) yield return batch.ToArray();
    }
}

// Keep one cache per permission scope. Cache only validated fragments.
public sealed class IntentDiscovery
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<
        (string Model,string Prompt,Fragment Part),Hypothesis> cache = new();

    public void Clear() => cache.Clear();

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static bool Supported(Hypothesis h,Fragment p) =>
        !(string.IsNullOrWhiteSpace(h.Quote) || !p.Text.Contains(h.Quote,StringComparison.Ordinal)
                || h.Aliases is { Length: > 4 } || h.Aliases?.Any(a=>string.IsNullOrWhiteSpace(a) || a.Length>100)==true
                || (!h.Uncertain && new[]{h.Outcome,h.Action,h.Object}.Any(string.IsNullOrWhiteSpace)));

    public static Hypothesis[] Validate(string json,Fragment[] parts)
    {
        if (json.Length > 1000000) throw new JsonException();
        var result = JsonSerializer.Deserialize<Hypothesis[]>(json,Web);
        if (result == null || result.Length != parts.Length) throw new JsonException();
        var expected = parts.ToDictionary(p => (p.Id,p.Revision,p.Field,p.Offset));
        foreach (var h in result)
        {
            if (h == null || !expected.Remove((h.Id,h.Revision,h.Field,h.Offset),out var p)
                || !Supported(h,p))
                throw new JsonException("Invalid evidence.");
        }
        return result;
    }

    public async Task<Discovery> RunAsync(IEnumerable<Fragment[]> batches,IIntentModel model,
        string promptVersion,CancellationToken ct = default)
    {
        var ok = new List<Hypothesis>();
        var pending = new List<Fragment>();
        var rejected = new List<Fragment>();
        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            var missing = new List<Fragment>();
            foreach (var part in batch)
                if (cache.TryGetValue((model.Version,promptVersion,part),out var cached)) ok.Add(cached);
                else missing.Add(part);
            if (missing.Count == 0) continue;
            // Retry only unresolved fragments once. Transport failures stay pending.
            for (int attempt=0;attempt<2 && missing.Count>0;attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var input=missing.ToArray();
                try
                {
                    var json=await model.AnalyzeAsync(promptVersion,input,ct);
                    if (json.Length>1_000_000) throw new JsonException();
                    using var doc=JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind!=JsonValueKind.Array) throw new JsonException();
                    var expected=input.ToDictionary(p=>(p.Id,p.Revision,p.Field,p.Offset));
                    var unique=new Dictionary<Fragment,Hypothesis?>();
                    foreach (var element in doc.RootElement.EnumerateArray())
                    {
                        Hypothesis? h;
                        try { h=element.Deserialize<Hypothesis>(Web); }
                        catch (JsonException) { continue; }
                        if (h==null || !expected.TryGetValue((h.Id,h.Revision,h.Field,h.Offset),out var part))
                            continue;
                        if (!unique.TryAdd(part,h)) unique[part]=null;
                    }
                    foreach (var part in input)
                    {
                        if (!unique.TryGetValue(part,out var h) || h==null || !Supported(h,part)) continue;
                        cache[(model.Version,promptVersion,part)]=h;
                        ok.Add(h);
                        missing.Remove(part);
                    }
                }
                catch (JsonException) { /* No trustworthy envelope. */ }
                catch (Exception e) when (!ct.IsCancellationRequested &&
                    e is TimeoutException or HttpRequestException or OperationCanceledException)
                {
                    pending.AddRange(missing);
                    missing.Clear();
                }
            }
            rejected.AddRange(missing);
        }
        return new(ok.ToArray(),pending.ToArray(),rejected.ToArray());
    }
}
