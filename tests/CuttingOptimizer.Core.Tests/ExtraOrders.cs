internal static partial class Program
{
    // 所有尺寸均以 0.1 mm 表示。实际输入、种子及输出由统一穷举入口逐单记录。
    private static IEnumerable<IrregularFixture> ExtraCases(int seed)
    {
        var rnd = new Random(seed);
        for(int i=0;i<6;i++)
            foreach(var sample in GenerateHoldouts(seed+i*7919)) yield return sample;
        for(int i=0;i<24;i++)
        {
            long[] stock = [..Enumerable.Range(0,(i%4)+1).Select(j=>(long)rnd.Next(39101,45500)+j*8300).Order()];
            long kerf = i%3==0 ? 0 : rnd.Next(1,58);
            bool between = i%3==2;
            long cap=stock[^1];
            int count=rnd.Next(8,13);
            long[] pieces = [..Enumerable.Range(0,count).Select(_=>rnd.NextInt64(1790,cap-kerf+1))];
            if(i%4==0)
                for(int k=0;k<count;k+=2) pieces[k]=cap/2+rnd.Next(-8,9)-kerf;
            if(i%4==1)
                for(int k=0;k<count;k++) pieces[k]=pieces[k%4];
            if(i%4==2)
                for(int k=1;k<count;k+=2)
                {
                    long s=stock[rnd.Next(stock.Length)];
                    pieces[k-1]=rnd.NextInt64(2000,s-2300);
                    pieces[k]=s-pieces[k-1]-kerf*(between?1:2)+rnd.Next(-2,3);
                }
            yield return new($"irregular-{seed}-{i}",stock,pieces,kerf,between);
        }
    }
}
