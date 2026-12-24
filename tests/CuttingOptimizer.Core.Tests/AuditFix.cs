using CuttingOptimizer.Core;
using System.Text.Json;

internal static partial class Program
{
    private static async Task<int> AuditOrder(string exe,string json,string id,int ms,SolveMode mode)
    {
        using var data = JsonDocument.Parse(File.ReadLines(json).Single(l=>l.Contains("\"id\":\""+id+"\"")));
        var s = data.RootElement;
        var order = new OrderSpec(id,[..s.GetProperty("s").Deserialize<long[]>()!],
            [..s.GetProperty("demand").Deserialize<DemandRow[]>()!],0,false,new(mode,ms,4,1024));
        var job = new ProductionRun(order,true,true);
        var result = await job.RunAsync(exe);
        foreach(var e in result.Report!.Timeline.Events)
            Console.WriteLine($"{e.At.TotalMilliseconds:0} {e.Detail}");
        CheckUnified(result);
        var plan = result.Plans.Single();
        var t = plan.Plan.Totals;
        Console.WriteLine($"{id} {mode} {ms}ms {t.Stock10/10m}mm {t.Bars} bars {t.PatternCount} methods {plan.Proof}");
        if(id=="192")
        {
            Console.WriteLine(JsonSerializer.Serialize(plan.Plan.Patterns));
            Equal((2988000L,46L),UnifiedRoles.Core(t));
            if (ms >= 30000) Equal(8,t.PatternCount);
            Equal(true,plan.Proof.Primary && plan.Proof.Secondary);
        }
        if(id=="r13") Equal(true,t.Stock10<=15600);
        if(id=="r12") Equal(true,t.Stock10<=14400);
        return 0;
    }

    private static async Task<int> AuditFix()
    {
        var options = new SolveOptions(SolveMode.Precise,6000,2,512);
        foreach (var order in new OrderSpec[] {
            new("audit-length",[60000,100000],[new(1,30000,3000)],0,false,options),
            new("audit-method",[100],[new(1,40,2),new(2,50,2)],0,false,options) })
        {
            var job = new ProductionRun(order,true,true);
            var run = await job.RunAsync(Environment.ProcessPath!);
            CheckUnified(run);
            var p = run.Plans.Single();
            Console.WriteLine($"{order.Material} {p.Plan.Totals} {p.Proof} {run.Report!.Groups[0].Offers[0].Note}");
            if (order.Material == "audit-length")
            {
                Equal(true,run.Report.Timeline.Events.Any(e=>e.Detail.Contains("fault-injection")));
                Equal(100000000L,p.Plan.Totals.Stock10);
                Equal(false,p.Proof.Primary);
                Equal(false,p.Proof.Secondary);
            }
            else
            {
                Equal(true,p.Proof.Primary && p.Proof.Secondary);
                Equal(2,p.Plan.Totals.PatternCount);
                Equal(false,run.Report.Groups[0].Offers[0].Note.Contains("已证明"));
            }
        }
        var clock = new ProductionRun(new OrderSpec("audit-clock",[100],
            [new(1,60,1),new(2,50,1),new(3,40,1),new(4,30,1)],0,false,options),true,true);
        var test = await clock.RunAsync(Environment.ProcessPath!);
        CheckUnified(test);
        var timeline = test.Report!.Timeline;
        var accepted = timeline.Events.Last(e=>e.Kind==SearchEventKind.Core).At;
        Equal(true,accepted>timeline.FirstFeasible);
        Equal(accepted,timeline.LastAccepted);
        Equal(true,timeline.Detail.Contains("用料已证最少。") && timeline.Detail.Contains("同用料根数已证最少。"));
        Console.WriteLine($"PASS hidden/duplicate {accepted} = {timeline.LastAccepted} {timeline.Detail}");
        Console.WriteLine($"PASS fault injection checks={checks}");
        return 0;
    }
}
