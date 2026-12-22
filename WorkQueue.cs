using System.Text.Json;

namespace AntiFragmentation;

// Local single-process reference. One live instance per protected file.
internal sealed class LocalState<T> where T:class,new()
{
    private readonly object gate = new();
    private readonly string path;
    public LocalState(string file)
    {
        path = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }
    public R Access<R>(Func<T,R> action,bool write = true)
    {
        lock (gate)
        {
            var state = File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))
                ?? throw new InvalidDataException() : new T();
            var result = action(state);
            if (write)
            {
                var temp = path+"."+Guid.NewGuid().ToString("N");
                try
                {
                    using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        JsonSerializer.Serialize(stream,state);
                        stream.Flush(true);
                    }
                    File.Move(temp,path,true);
                }
                finally { File.Delete(temp); }
            }
            return result;
        }
    }
}

public sealed record Work(string Id,string Stage,long Revision,DateTimeOffset Due,int Attempts=0,
    Guid? Token=null,DateTimeOffset? Until=null,string? Output=null,bool Failed=false)
{
    public string Key => JsonSerializer.Serialize(new[]{Id,Stage});
}

public sealed class WorkQueue(string file)
{
    private readonly LocalState<Dictionary<string,Work>> state = new(file);

    public bool Enqueue(string id,string stage,long revision,DateTimeOffset now) => state.Access(rows =>
    {
        var work = new Work(id,stage,revision,now);
        if (rows.TryGetValue(work.Key,out var old) && old.Revision>=revision) return false;
        rows[work.Key] = work;
        return true;
    });

    public Work? Lease(DateTimeOffset now,TimeSpan duration)
    {
        if (duration<=TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        return state.Access<Work?>(rows =>
        {
            var w = rows.Values.Where(w=>w.Output==null && !w.Failed && w.Due<=now &&
                (w.Until==null || w.Until<=now)).OrderBy(w=>w.Due).ThenBy(w=>w.Key,StringComparer.Ordinal).FirstOrDefault();
            if (w==null) return null;
            return rows[w.Key] = w with { Token=Guid.NewGuid(),Until=now+duration,Attempts=w.Attempts+1 };
        });
    }

    private bool Update(Work lease,DateTimeOffset now,Func<Work,Work> change) => state.Access(rows =>
    {
        if (!rows.TryGetValue(lease.Key,out var w) || w.Revision!=lease.Revision || w.Token==null ||
            w.Token!=lease.Token || !(w.Until>now)) return false;
        rows[w.Key] = change(w);
        return true;
    });

    public bool Renew(Work w,DateTimeOffset now,TimeSpan duration) =>
        duration>TimeSpan.Zero && Update(w,now,x=>x with { Until=now+duration });
    public bool Commit(Work w,DateTimeOffset now,string output) =>
        Update(w,now,x=>x with { Output=output ?? throw new ArgumentNullException(nameof(output)),Token=null,Until=null });
    public bool Retry(Work w,DateTimeOffset now) => Update(w,now,x=>x with {
        Token=null,Until=null,Failed=x.Attempts>=5,Due=now.AddSeconds(Math.Pow(2,Math.Min(x.Attempts,8))) });
    public Work[] Snapshot() => state.Access(rows=>rows.Values.ToArray(),false);

    public Task DrainAsync(int workers,Func<Work,CancellationToken,Task<string>> process,CancellationToken ct)
    {
        if (workers is <1 or >32) throw new ArgumentOutOfRangeException(nameof(workers));
        return Task.WhenAll(Enumerable.Range(0,workers).Select(async _ =>
        {
            while (!ct.IsCancellationRequested && Lease(DateTimeOffset.UtcNow,TimeSpan.FromMinutes(2)) is { } job)
            {
                try
                {
                    var output = await process(job,ct);
                    ct.ThrowIfCancellationRequested();
                    Commit(job,DateTimeOffset.UtcNow,output);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is TimeoutException or HttpRequestException)
                { Retry(job,DateTimeOffset.UtcNow); }
            }
        }));
    }
}
