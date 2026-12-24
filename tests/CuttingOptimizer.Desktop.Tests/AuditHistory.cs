using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CuttingOptimizer.Core;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static void CheckLegacyFiles(string destination,string[] sources)
    {
        Directory.CreateDirectory(destination);
        var mixed = new HistoryStore(Path.Combine(destination,"mixed.json"));
        for (int i=0; i<sources.Length; i++)
        {
            var original = File.ReadAllBytes(sources[i]);
            using var json = JsonDocument.Parse(original);
            int version = json.RootElement.GetProperty("Version").GetInt32();
            Check(version == i+1,$"source v{version}");
            var local = Path.Combine(destination,$"input-{version}.json");
            File.WriteAllBytes(local,original);
            var store = new HistoryStore(Path.Combine(destination,$"inherited-{version}.json"),local);
            var run = store.List().Select(e=>e.Open()).First(r=>r.Successful);
            Check(!store.Add(run) && store.List().First().Open().Successful &&
                File.ReadAllBytes(local).SequenceEqual(original),$"inherit v{version} without rewriting");
            Check(!mixed.Add(run) && mixed.List().Length==Math.Min(version,5),$"mixed through v{version}");
        }
        Check(mixed.List().Length==5 && mixed.List().All(e=>e.Open().Successful),"mixed legacy read back");
    }

    private static async Task CheckStoppedHistory(string worker,string output)
    {
        var path = Path.Combine(output,"stop.json");
        var store = new HistoryStore(path);
        var order = new OrderSpec("首解停止",[60000,100000],[new(1,30000,6)],0,false,
            new(SolveMode.Extreme,0,2,512),new(null));
        var job = new ProductionRun(order,true,true);
        Calculation? checkpoint = null;
        var result = await job.RunAsync(worker,(_,_)=>{checkpoint = job.Latest; job.Stop();});
        var outcome = result.Plans.Single();
        Check(outcome.Result.Detail.Contains("用户手动停止") && outcome.Result.Detail.Contains("余料搜索未启动"),
            "manual stop distinguishes skipped stages");
        Check(outcome.Plan.Totals.Bars==2 && outcome.Proof is { BarBound:3, Primary:false } &&
            outcome.Result.Reason==StopReason.Stopped,"conditional three bars cannot reject a feasible two-bar stop");
        Check(store.List().Length==0 && !store.SaveRun(checkpoint!,null) &&
            store.List().Single().Open().Report!.Timeline.Reason==null,"extreme checkpoint reopens");
        Check(!store.SaveRun(result,null) && store.List().Single().Open().Successful,"same ID finalizes in place");
        var id = store.List().Single().Id;
        for(int i=2;i<=5;i++)
            Check(!store.Add(result) && store.List().Length==i && store.List().Any(e=>e.Id==id),"retain prior history");
        var rows = store.List();
        rows[2]=rows[2] with { Plans=[] };
        var options=SolveSession.Protocol;
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows,options)));
        var damaged=JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,object>
            { ["Version"]=6,["Entries"]=rows,["Digest"]=digest },options);
        File.WriteAllBytes(path,damaged);
        Check(store.Add(result) && store.List().Length==5 && store.List().All(e=>e.Id!=rows[2].Id) &&
            rows.Where((_,i)=>i!=2).All(x=>store.List().Any(y=>x.Id==y.Id)),"one invalid entry retains four valid entries");
        Check(File.ReadAllBytes(Directory.GetFiles(output,"stop.json.*.bad").Single()).SequenceEqual(damaged),
            "quarantine is byte-identical");
        File.WriteAllText(path,"{");
        Check(store.Add(result) && store.List().Length==1 &&
            Directory.GetFiles(output,"stop.json.*.bad").Any(f=>File.ReadAllText(f)=="{"),"preserve malformed original");
        var before = File.ReadAllBytes(path);
        try { store.Add(result with { Plans=[outcome with {Proof=outcome.Proof with {Secondary=true}}] });
              throw new Exception("invalid snapshot accepted"); }
        catch(InvalidDataException) { Check(before.SequenceEqual(File.ReadAllBytes(path)),"invalid write preserves file"); }
        Console.WriteLine("PASS stopped run, 0-5 history, checkpoint, partial recovery and original bytes");
    }
}
