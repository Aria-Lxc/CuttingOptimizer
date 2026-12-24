internal static partial class Program
{
    // Independent of runtime solver. Offset is logged before generation. 0 = sealed post-release suite A.
    // All lengths are in tenths of a millimetre; changes are to sizes/multiplicities, not just row order.
    private static IEnumerable<IrregularFixture> GenerateHoldouts(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, 1000000000);
        int seed = 71348509 + offset;
        Random rng = new(seed);
        long a = rng.Next(9350,14700), b = rng.Next(18300,22500), c = rng.Next(23900,28200);
        yield return new($"blind-single-{seed}", [59611],
            [a,a,a,a,a,b,b,b,c,c,rng.Next(1000,5000),rng.Next(30000,38600)]);
        seed = 91435011 + offset;
        rng = new(seed);
        long[] stocks = [42137,56011,66179];
        List<long> pieces = [rng.Next(63600,65500)];
        foreach (var stock in stocks)
        {
            long load = stock - rng.Next(1,18);
            long x = rng.Next(9900,17100), y = rng.Next(8100,12400);
            pieces.AddRange([x,load-x-y,y]);
        }
        yield return new($"blind-tight-{seed}", stocks, [.. pieces]);
        seed = 51738819 + offset;
        rng = new(seed);
        a = rng.Next(9700,11800); b = rng.Next(17400,21100);
        yield return new($"blind-per-piece-{seed}", [49801,60117],
            [a,a,a,b,b,b,rng.Next(50100,57100),rng.Next(20100,26200),rng.Next(34500,41200),rng.Next(12300,19700)],53);
        seed = 17261241 + offset;
        rng = new(seed);
        stocks = [40031,59357,64763];
        pieces = [];
        foreach (var stock in stocks)
        {
            long load = stock - 2*31 - rng.Next(3,1500);
            long x = rng.Next(5000,12700), y = rng.Next(9000,16700);
            pieces.AddRange([y,x,load-x-y]);
        }
        yield return new($"blind-between-{seed}", stocks,[.. pieces],31,true);
        seed = 74531697 + offset;
        rng = new(seed);
        pieces = [];
        for(int j = 0; j < 7; ++j) pieces.Add(rng.Next(30100,34400));
        for(int j = 0; j < 5; ++j) pieces.Add(rng.Next(4100,7900));
        yield return new($"blind-halves-{seed}", [62011,66931],[.. pieces]);
        seed = 18018643 + offset;
        rng = new(seed);
        a = rng.Next(11300,12400); b = rng.Next(14100,16200);
        yield return new($"blind-mixed-{seed}", [48991,60113],
            [a,a,a,a,b,b,b,rng.Next(27900,33700),rng.Next(22900,27000),rng.Next(15300,20800),rng.Next(50200,58000)]);
    }
}
