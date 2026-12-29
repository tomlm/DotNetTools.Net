// dotnet/runtime#137903: threads allocating finalizable objects at once. Args: threads, weak|plain, seconds.
int threads = int.Parse(args[0]);
bool weak = args[1] == "weak";
long end = Environment.TickCount64 + 1000 * int.Parse(args[2]);
long total = 0;
var all = Enumerable.Range(0, threads).Select(n => new Thread(() =>
{
    var random = new Random(n);
    var keep = new object[256];
    long count = 0;
    while (Environment.TickCount64 < end)
        for (int i = 0; i < 1000; i++, count++)
        {
            var array = new float[random.Next(4, 512)];
            keep[i & 255] = weak ? new WeakReference(array) : array;
        }
    Interlocked.Add(ref total, count);
})).ToList();
all.ForEach(t => t.Start());
all.ForEach(t => t.Join());
Console.WriteLine($"survived, {total} allocations");
