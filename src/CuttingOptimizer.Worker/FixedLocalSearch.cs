using System.Collections.Immutable;
using System.Diagnostics;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Worker;

// Bounded feasible-neighborhood repair. It never says the neighborhood or global space is exhausted.
// Exchange a piece, or transfer one, between two current bars (also try whole repeat batches).
// Retain the two original bar sizes and all piece multiplicities; an independent verifier checks each promoted plan.
internal static class FixedLocalSearch
{
    public static VerifiedPlan Run(VerifiedPlan seed, SolveRequest request, double seconds, bool remnants,
        Action<SolveUpdate> push)
    {
        if(seconds < .04 || seed.Totals.Bars < 2 || seed.Patterns.Length > 160) return seed;
        var original = seed;
        var baseline = (seed.Totals.Stock10,seed.Totals.Bars,seed.Totals.Pieces,seed.Totals.Product10);
        var clock = Stopwatch.StartNew();
        int visits = 0, improved = 0;
        long[] stock = [.. seed.Input.Stocks10.Order()];
        Publish(seed); // reports actual entry into this bounded fallback, even if no candidate improves
        for (int round=0; round<3 && !Over(); round++)
        {
            var patterns=seed.Patterns;
            var map=patterns.ToDictionary(Key,p=>p,StringComparer.Ordinal);
            bool changed=false;
            for(int i=0;i<patterns.Length && !changed && !Over();i++)
                for(int j=i;j<patterns.Length && !changed && !Over();j++)
                {
                    var a=patterns[i]; var b=patterns[j];
                    long max = i==j ? a.Repeat/2 : Math.Min(a.Repeat,b.Repeat);
                    if(max==0) continue;
                    var cutA=a.Cuts.Select(x=>x.Length10).Append(0).ToArray();
                    var cutB=b.Cuts.Select(x=>x.Length10).Append(0).ToArray();
                    foreach(long x in cutA)
                    {
                        if(changed || Over()) break;
                        foreach(long y in cutB)
                        {
                            if(changed || Over()) break;
                            if(++visits>28000 || x==y) continue;
                            long la=a.Stock10-a.Waste10-x+y, lb=b.Stock10-b.Waste10-y+x;
                            if(!Fits(a.Stock10,la) || !Fits(b.Stock10,lb)) continue;
                            var ca=new VerifiedPattern(a.Stock10,Edit(a.Cuts,x,y),1,a.Stock10-la);
                            var cb=new VerifiedPattern(b.Stock10,Edit(b.Cuts,y,x),1,b.Stock10-lb);
                            if (ca.Cuts.IsEmpty || cb.Cuts.IsEmpty) continue;
                            string ak=Key(a),bk=Key(b),ck=Key(ca),dk=Key(cb);
                            if ((ak,bk)==(ck,dk) || (ak,bk)==(dk,ck)) continue;
                            foreach(long n in max==1 ? new[]{1L} : new[]{max,1L})
                            {
                                var next=new Dictionary<string,VerifiedPattern>(map,StringComparer.Ordinal);
                                Change(ak,a,-n); Change(bk,b,-n); Change(ck,ca,n); Change(dk,cb,n);
                                var before=Score(patterns,remnants);
                                if(Score(next.Values,remnants).CompareTo(before)>=0) continue;
                                var raw=new Candidate(seed.Input.Id,seed.Input.Material,
                                    [..next.Values.Select(v=>new CandidatePattern(seed.Input.Material,v.Stock10,v.Cuts,v.Repeat,v.Waste10))]);
                                var checkedPlan=SolveSession.Restore(request);
                                checkedPlan.Accept(new(request.JobId,raw));
                                if(checkedPlan.Best is not { } answer ||
                                    (answer.Totals.Stock10,answer.Totals.Bars,answer.Totals.Pieces,answer.Totals.Product10)!=baseline)
                                    throw new InvalidDataException("局部重组改变固定目标或需求数量。");
                                seed=answer; changed=true; improved++;
                                Publish(seed);
                                break;

                                void Change(string k,VerifiedPattern entry,long delta)
                                {
                                    long n2=next.TryGetValue(k,out var existing)?existing.Repeat+delta:delta;
                                    if(n2<0) throw new InvalidDataException("局部重组根数越界。");
                                    if(n2==0) next.Remove(k);
                                    else next[k]=entry with { Repeat=n2 };
                                }
                            }
                        }
                    }
                }
            if(!changed) break;
        }
        return improved==0 ? original : seed;

        bool Over() => visits>=28000 || clock.Elapsed.TotalSeconds>=seconds;
        bool Fits(long length,long load)
        {
            if(load<=0 || load>length) return false;
            // Same normalized stock policy as the independent candidate validator.
            return stock.FirstOrDefault(s=>s>=load)==length;
        }
        void Publish(VerifiedPlan result) => push(new(request.JobId,new(result.Input.Id,result.Input.Material,
            ProductionRun.ToPatterns(result)),Refinement.LocalSearch));
    }

    private static ImmutableArray<Cut> Edit(ImmutableArray<Cut> source,long remove,long add)
    {
        var map=source.ToDictionary(p=>p.Length10,p=>p.Quantity);
        if (remove>0 && --map[remove]==0) map.Remove(remove);
        if (add>0) map[add]=map.GetValueOrDefault(add)+1;
        return [..map.OrderBy(x=>x.Key).Select(x=>new Cut(x.Key,x.Value))];
    }

    private static string Key(VerifiedPattern p) =>
        FormattableString.Invariant($"{p.Stock10}:")+string.Join(',',p.Cuts.Select(x=>FormattableString.Invariant($"{x.Length10}x{x.Quantity}")));

    private static (long, long, long) Score(IEnumerable<VerifiedPattern> plan,bool remnant)
    {
        int methods=0;long tails=0,longest=0;
        foreach(var p in plan)
        {
            methods++;
            if(p.Waste10==0) continue;
            tails+=p.Repeat;
            longest=Math.Max(longest,p.Waste10);
        }
        return remnant ? (tails,-longest,methods) : (methods,-longest,tails);
    }
}
