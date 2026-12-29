// Things ordinary console apps do that a single-threaded runtime may not support.
using System.Diagnostics;

var clock = Stopwatch.StartNew();
Try("Thread.Sleep(200)", () => { clock.Restart(); Thread.Sleep(200); return $"slept {clock.ElapsedMilliseconds >= 190}"; });
Try("Task.Delay(50).Wait()", () => { Task.Delay(50).Wait(); return "returned"; });
Try("Task.Run(..).Result", () => Task.Run(() => 42).Result.ToString());
Try("new Thread().Start()", () => { var t = new Thread(() => { }); t.Start(); t.Join(); return "returned"; });

bool ran = false;
_ = Task.Run(() => ran = true);
Console.WriteLine("press a key");
Console.ReadKey(true);
Console.WriteLine($"background task ran while ReadKey blocked: {ran}");
await Task.Delay(10);
Console.WriteLine($"background task ran after an await: {ran}");

static void Try(string name, Func<string> f)
{
    try { Console.WriteLine($"{name}: {f()}"); }
    catch (Exception e) { Console.WriteLine($"{name}: {(e.InnerException ?? e).GetType().Name}: {(e.InnerException ?? e).Message}"); }
}
