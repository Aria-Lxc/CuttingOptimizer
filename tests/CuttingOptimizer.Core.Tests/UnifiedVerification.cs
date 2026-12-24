using CuttingOptimizer.Core;

internal static partial class Program
{
    private static async Task<int> VerifyUnifiedBind(string worker, string csvPath, int offset, bool extended=false)
    {
        int n=0, methods=0, remnants=0;
        using var csv = new StreamWriter(csvPath,false) { AutoFlush = true };
        csv.WriteLine("case,stocks10,pieces10,kerf10,between,gross10,bars,fixed-reference-methods,actual-methods,reference-longest10,actual-longest10,reference-tails,actual-tails,reference-remnant-methods,actual-remnant-methods,total-proof,bars-proof,options,firstMs,bestCoreMs,elapsedMs,workerPeakBytes,reason");
        var unique = new IrregularFixture("same-single-seat",[60000],[30000,30000,30000,30000]);
        var fewer = new IrregularFixture("tails-before-peak",[200],[140,120,100,90,90,30,20,20]);
        var trade = new IrregularFixture("two-roles-diverge",[200,220],[110,120,110,110,90,110,50,130,100]);
        var barConflict = new IrregularFixture("exclude-extra-rod",[50,60],[20,20,20,20,20,20,30,30,30,30,30,30]);
        var samples = extended ? ExtraCases(offset) : new[] {unique,trade,barConflict,fewer}.Concat(GenerateHoldouts(offset));
        foreach (var f in samples)
        {
            var expected = IrregularOracle.Solve(f.Pieces10,f.Stock10,f.Kerf10,f.Between);
            var rows = f.Pieces10.GroupBy(x => x).Select((x,i) => new DemandRow(i+1,x.Key,x.LongCount()));
            var order = new OrderSpec(f.Name,[.. f.Stock10],[.. rows],f.Kerf10,f.Between,
                new(SolveMode.Precise,16000,4,1024));
            Equal(true, IndependentBounds.Stock(order, f.Pieces10.Sum()) <= expected.Gross10);
            var job = new ProductionRun(order,true,true);
            var run = await job.RunAsync(worker);
            CheckUnified(run);
            var offers = run.Report!.Groups[0].Offers;
            var m=offers[0]; var r=offers[1];
            Equal(expected.Gross10,m.Plan.Totals.Stock10);
            Equal(expected.MinBars,(int)m.Plan.Totals.Bars);
            Equal(true,m.Profile.Methods >= expected.FixedMethods);
            Equal(true,r.Profile.WasteBars >= expected.FewestTails);
            foreach(var o in offers) Recheck(f,o.Plan);
            bool matchedMethod = m.Profile.Methods == expected.FixedMethods;
            bool matchedRemnant = (r.Profile.WasteBars,r.Profile.LongestWaste10,r.Profile.Methods) ==
                ((long)expected.FewestTails,expected.LongestRemnant10,expected.RemnantMethods);
            if (f==fewer) Equal((3L,100L,4),(r.Profile.WasteBars,r.Profile.LongestWaste10,r.Profile.Methods));
            if (m.Note.Contains("已证明")) Equal(true,matchedMethod);
            methods += matchedMethod?1:0; remnants += matchedRemnant?1:0;
            if (f==unique)
            {
                Equal(2,offers.Length);
                Equal(SearchOffer.KeyFor(m.Plan),SearchOffer.KeyFor(r.Plan));
            }
            if (f==trade)
            {
                Equal(true,matchedMethod && matchedRemnant);
                Equal(true,m.Profile.Methods < r.Profile.Methods);
                Equal(true,m.Profile.LongestWaste10 < r.Profile.LongestWaste10);
            }
            if (f==barConflict)
            {
                Equal(1,expected.MinMethods);
                Equal(2,expected.FixedMethods);
                Equal(2,m.Profile.Methods);
                Equal(5L,m.Plan.Totals.Bars);
            }
            var proof = run.Plans[0].Proof;
            csv.WriteLine(FormattableString.Invariant($"{f.Name},{string.Join('|',f.Stock10)},{string.Join('|',f.Pieces10)},{f.Kerf10},{f.Between},{m.Plan.Totals.Stock10},{m.Plan.Totals.Bars},{expected.FixedMethods},{m.Profile.Methods},{expected.LongestRemnant10},{r.Profile.LongestWaste10},{expected.FewestTails},{r.Profile.WasteBars},{expected.RemnantMethods},{r.Profile.Methods},{proof.Primary},{proof.Secondary},{offers.Length},{run.Report.Timeline.FirstFeasible?.TotalMilliseconds:F2},{run.Report.Timeline.BarsBestAt?.TotalMilliseconds:F2},{job.Elapsed.TotalMilliseconds:F2},{job.LastResult!.PeakMemoryBytes},{job.LastResult.Reason}"));
            Console.WriteLine($"{f.Name}: stock={m.Plan.Totals.Stock10/10d} mm bars={m.Plan.Totals.Bars} methods={m.Profile.Methods}/{expected.FixedMethods} longest={r.Profile.LongestWaste10/10d}/{expected.LongestRemnant10/10d}");
            n++;
        }
        await VerifyBudgetFallback(worker);
        var cancelOrder = new OrderSpec("manual stop",[60000,66000],[new(1,23917,80),new(2,13137,40),new(3,9851,58)],
            0,false,new(SolveMode.Extreme,0,2,512),new(null));
        var cancel = new ProductionRun(cancelOrder,true,true);
        var task = cancel.RunAsync(worker);
        while (cancel.Latest?.Plans.IsEmpty != false && !task.IsCompleted) await Task.Delay(5);
        cancel.Stop();
        var final = await task;
        CheckUnified(final);
        Equal(StopReason.Stopped,final.Plans[0].Result.Reason);
        Console.WriteLine($"PASS Unified oracle primary={n}/{n}, methods={methods}/{n}, remnants={remnants}/{n} seedOffset={offset} checks={checks}");
        return n==methods && n==remnants ? 0 : 2;
    }

    private static async Task VerifyBudgetFallback(string worker)
    {
        var batch = new BatchInput("强制超限-65种合成");
        batch.AddStock("100");
        long[] lengths = [.. Enumerable.Range(100,65).Select(i=>(long)i)];
        foreach (var l in lengths) batch.AddDemand(InputNumbers.FormatLength10(l),"2");
        var input = batch.Prepare();
        var candidate = new Candidate(input.Id,input.Material,
            [.. lengths.Select(l=>new CandidatePattern(input.Material,1000,[new Cut(l,2)],1))]);
        var basePlan = batch.Validate(candidate);
        var session = new SolveSession(batch,true,0,
            new(PlanSearch.UnifiedRemnants,0,ProductionRun.ToPatterns(basePlan)));
        long found = basePlan.Patterns.Max(v=>v.Waste10);
        int checksReceived=0;
        var status = await session.RunWithOptionsAsync(worker,new(SolveMode.Precise,6000,2,512),candidate: p =>
        {
            Equal(UnifiedRoles.Core(basePlan.Totals),UnifiedRoles.Core(p.Totals));
            Equal(basePlan.Totals.Pieces,p.Totals.Pieces);
            found = Math.Max(found,p.Patterns.Max(v=>v.Waste10));
            checksReceived++;
        });
        Equal(StopReason.Completed,status.Reason);
        Equal(true,session.FixedSizeLimited);
        Equal(true,session.FixedLocalUpdates>=2 && checksReceived>=2);
        Equal(true,found>basePlan.Patterns.Max(v=>v.Waste10));
        Equal(false,session.WorkerClaimsMethodMinimum);
        Console.WriteLine($"PASS 65-size forced model limit -> bounded local repair, longest {basePlan.Patterns.Max(v=>v.Waste10)/10d}→{found/10d}mm, same gross/bars, no global proof");
    }

    private static void CheckUnified(Calculation report)
    {
        Equal(1,report.ExpectedPlanCount);
        Equal(true,report.Successful);
        Equal(true,report.UsesUnified);
        Equal(1,report.Report!.Groups.Length);
        var o=report.Report.Groups[0].Offers;
        Equal(UnifiedRoles.MethodsKey,o[0].Key);
        Equal(UnifiedRoles.RemnantsKey,o[1].Key);
        Equal(true,o.Length is >= 2 and <=5);
        Equal(o.Length,o.DistinctBy(x=>x.Key).Count());
        Equal(SearchOffer.KeyFor(report.Plans[0].Plan),SearchOffer.KeyFor(o[0].Plan));
        foreach(var x in o)
        {
            var valid = report.Order.Verify(x.Plan.Patterns,x.Plan.Totals);
            Equal(UnifiedRoles.Core(o[0].Plan.Totals),UnifiedRoles.Core(valid.Totals));
            Equal(true,x.Profile.Methods >= o[0].Profile.Methods);
            Equal(true,UnifiedRoles.RemnantRank(x.Profile).CompareTo(UnifiedRoles.RemnantRank(o[1].Profile)) >= 0);
        }
    }
}
