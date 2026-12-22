using System.Text.Json;
namespace AntiFragmentation;

internal static class LocalModelChecks
{
    private sealed class Stub
    {
        public int Citation;
        public Task<string> Run(JsonElement root,CancellationToken ct)
        {
            string result;
            if (root.GetProperty("task").GetString()=="intent")
            {
                var p=root.GetProperty("fragments")[0];
                result=JsonSerializer.Serialize(new[]{new Hypothesis(p.GetProperty("id").GetString()!,1,
                    "title",0,"Align","align","tiles","sky mosaic",false)});
            }
            else if (root.GetProperty("task").GetString()=="pair")
                result=JsonSerializer.Serialize(new PairVerdict("A","B","Similar","A","B","Same component"));
            else result=JsonSerializer.Serialize(new Challenge("Possible overlap","Separate trials",true,[Citation]));
            return Task.FromResult(result);
        }
    }
    public static async Task Run(Finding finding,Action<bool,string> check)
    {
        var stub=new Stub();
        var model=new LocalModel("test",stub.Run) { SupportsPairs=true };
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try { await model.AnalyzeAsync("v1",[],cancelled.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { check(true,"04 cancellation before inference"); }
        var pair=await model.CompareAsync(new("A",1,"A","",[]),new("B",1,"B","",[]),default);
        check(pair.Relation=="Similar","05 in-process pair contract");
        Fragment[] fragments=[new("X",1,"title",0,"Align tiles")];
        var text=await model.AnalyzeAsync("v1",fragments,default);
        check(IntentDiscovery.Validate(text,fragments).Single().Id=="X","04 local payload");
        check((await model.ChallengeAsync(finding)).Uncertain,"07 independent challenge");
        stub.Citation=99;
        try { await model.ChallengeAsync(finding); throw new Exception("Invalid citation accepted"); }
        catch (JsonException) { check(true,"07 invalid citation rejected"); }
    }
}
