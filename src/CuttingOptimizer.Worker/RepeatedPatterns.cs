using System.Diagnostics;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Worker;

internal static partial class MethodSearch
{
    // 只构造切法上界。先固定已验定尺用量，以各规格件数和各定尺根数的公约数缩量。
    // 分批重启，逐步放开单根余料带和缩量。后续整单模型仍允许改变定尺分配。
    private static void RepeatedPatterns(VerifiedPlan seed, List<Pattern> pool, double seconds,
        Action<List<CandidatePattern>> promote)
    {
        var input = seed.Input;
        int best = seed.Totals.PatternCount;
        if (seconds < .08 || best < 4 || seed.Totals.Bars > 256 || input.PieceCount > 5000 || pool.Count < 16)
            return;
        var watch = Stopwatch.StartNew();
        var order = input.Demands;
        int n = order.Length;
        var quota = order.Select(r=>r.Quantity).Concat(seed.Usage.Select(s=>s.Bars)).ToArray();
        long gcd = quota.Aggregate(StockReachability.Gcd);
        var stock = seed.Usage.Select((s,i)=>(s.Stock10,Index:n+i)).ToDictionary(x=>x.Stock10,x=>x.Index);
        var random = new Random(73);
        long waste = seed.Totals.Waste10;
        long band = Math.Min(waste, 4 * (waste / seed.Totals.Bars + 1));
        int depthCap = Math.Min(24,best-1);
        var path = new (PackedPattern Row, long Repeats)[depthCap];
        var indices = Enumerable.Range(0,n).OrderByDescending(i=>order[i].Length10).ToArray();
        var data = pool.Where(p=>stock.ContainsKey(p.Stock)).Select(p=>new PackedPattern(p,
            [.. indices.Where(i=>p.Counts[i]>0).Select(i=>(i,p.Counts[i])), (stock[p.Stock],1L)])).ToArray();
        int visits = 0;
        if (gcd > 1) Search(gcd,band,seconds*.52);
        Search(1,band,seconds*.78);
        Search(1,waste,seconds);

        void Search(long scale, long limit, double until)
        {
            var available = data.Where(a=>a.Pattern.Waste<=limit && a.Pattern.Max>=scale).ToArray();
            if (available.Length==0 || watch.Elapsed.TotalSeconds>=until) return;
            var left = quota.Select(q=>q/scale).ToArray();
            var active = Enumerable.Range(0,depthCap+1).Select(_=>new int[available.Length]).ToArray();
            for(int i=0;i<available.Length;i++) active[0][i]=i;
            var maxBatch = new long[available.Length];
            bool expired = false;
            for(int attempt=0;attempt<4096 && !expired && best>1;attempt++)
                Visit(0,available.Length,seed.Totals.Bars/scale,waste/scale);

            void Visit(int depth,int count,long bars,long remainingWaste)
            {
                if (expired || ++visits>120000 || watch.Elapsed.TotalSeconds>=until) { expired=true; return; }
                if (bars==0)
                {
                    if (remainingWaste!=0 || left.Any(x=>x!=0) || depth>=best) return;
                    List<CandidatePattern> raw=[];
                    for(int j=0;j<depth;j++)
                    {
                        var (row,repeats)=path[j];
                        raw.Add(new(input.Material,row.Pattern.Stock,
                            [..row.Cuts.Where(c=>c.Index<n).Select(c=>new Cut(order[c.Index].Length10,c.Count))],
                            repeats*scale,row.Pattern.Waste));
                    }
                    promote(raw);
                    best=depth;
                    return;
                }
                if (depth>=depthCap || depth+1>=best) return;
                Span<int> frequency=stackalloc int[n];
                frequency.Clear();
                int size=0;
                long largest=0;
                var next=active[depth+1];
                for(int j=0;j<count;j++)
                {
                    int id=active[depth][j];
                    var row=available[id];
                    long cap=row.Pattern.Waste==0 ? bars : Math.Min(bars,remainingWaste/row.Pattern.Waste);
                    foreach(var c in row.Cuts)
                    {
                        cap=Math.Min(cap,left[c.Index]/c.Count);
                        if(cap==0) break;
                    }
                    if(cap==0) continue;
                    next[size++]=id;
                    maxBatch[id]=cap;
                    largest=Math.Max(largest,cap);
                    foreach(var c in row.Cuts) if(c.Index<n) frequency[c.Index]++;
                }
                if(largest*(best-depth-1)<bars) return;
                // 在可选切法较少的规格中变化顺序，偏好大批量、能结清多项需求的切法。
                int pivot=-1;
                double fewest=double.MaxValue;
                foreach(int i in indices)
                {
                    if(left[i]==0) continue;
                    if(frequency[i]==0) return;
                    double score=frequency[i]*(.5+random.NextDouble());
                    if(score<fewest) (pivot,fewest)=(i,score);
                }
                if(pivot<0) return;
                (double Score,int Id,long Batch) first=(0,-1,0),second=first;
                for(int j=0;j<size;j++)
                {
                    int id=next[j];
                    var row=available[id];
                    if(row.Pattern.Counts[pivot]==0) continue;
                    for(long copies=maxBatch[id];copies>=1;copies--)
                    {
                        double score=copies+4*random.NextDouble();
                        foreach(var c in row.Cuts)
                            if(c.Index<n && copies*c.Count==left[c.Index]) score+=2;
                        if(score>first.Score) {second=first;first=(score,id,copies);}
                        else if(score>second.Score) second=(score,id,copies);
                    }
                }
                Choose(first.Id,first.Batch);
                if(bars<=10 && second.Id>=0 && !expired) Choose(second.Id,second.Batch);

                void Choose(int id,long copies)
                {
                    var row=available[id];
                    path[depth]=(row,copies);
                    foreach(var c in row.Cuts) left[c.Index]-=copies*c.Count;
                    Visit(depth+1,size,bars-copies,remainingWaste-copies*row.Pattern.Waste);
                    foreach(var c in row.Cuts) left[c.Index]+=copies*c.Count;
                }
            }
        }
    }
}
