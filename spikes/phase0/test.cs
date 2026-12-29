#:package Microsoft.Playwright@1.64.1
#:property PublishAot=false
// Runs the host in Chromium: dotnet run test.cs [part of a test name]. "soak" and "stress" only run when named.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

string here = Path.GetDirectoryName(SourcePath())!, filter = args.FirstOrDefault() ?? "";
const string Site = "http://127.0.0.1:8123";
const string Template = "?app=/apps/ansi/ConsoloniaAppTemplate/ConsoloniaAppTemplate.dll", TextApp = "?app=/apps/ansi/ConsoloniaText/ConsoloniaText.dll";
static string App(string name, string framework = "net11.0") => $"?app=/apps/{framework}/{name}/{name}.dll";

var tests = new (string Name, string Address, Func<Tab, Task> Test)[]
{
    ("Hello", App("Hello") + "&arg=a%20b&arg=ü", async t => { await t.Ends("exit 7"); t.Check(t.Output.Contains("a b") && t.Output.Contains("\\u00FC"), "arguments"); }),
    ("Command line in args", App("Hello") + "&args=this is  \"a test\" %2B1 \"\" \\\"q&arg=x y", async t =>
    {
        await t.Ends("exit 7"); t.Check(t.Output.Contains("""args: ["this","is","a test","\u002B1","","\u0022q","x y"]"""), "arguments");
    }),
    ("ReadKey leaves the page responsive", App("Keys"), async t =>
    {
        await t.Prints("press a key");
        int ticks = await t.Page.EvaluateAsync<int>("() => new Promise(done => { let n = 0; const i = setInterval(() => n++, 10); setTimeout(() => { clearInterval(i); done(n); }, 1000); })");
        t.Check(ticks > 80, $"{ticks} of 100 timer ticks ran while blocked");
        await t.Page.Keyboard.TypeAsync("x"); await t.Prints("name? "); await t.Page.Keyboard.TypeAsync("Bob\r");
        await t.Prints("hi Bob"); await t.Ends("exit 0");
    }),
    ("async Task<int> Main", App("AsyncInt"), async t => { await t.Prints("press a key"); await t.Page.Keyboard.TypeAsync("z"); await t.Ends("exit 3"); }),
    ("Generated async entry point, net10", App("AsyncMain", "net10.0") + "&mode=entry", t => t.Ends("exit 0")),
    ("Known failure: generated async entry point, net11", App("AsyncMain") + "&mode=entry", t => t.Ends("threw System.DllNotFoundException")),
    ("Known failure: runtime-async", App("AsyncMain", "rtasync"), t => t.Ends("threw System.InvalidProgramException")),
    ("Threads and blocking waits, net10", App("Limits", "net10.0"), async t => { await t.Prints("press a key"); await t.Page.Keyboard.TypeAsync("k"); await t.Ends("exit 0"); }),
    ("Threads and blocking waits, net11", App("Limits"), async t => { await t.Prints("press a key"); await t.Page.Keyboard.TypeAsync("k"); await t.Ends("exit 0"); }),

    ("Consolonia mouse, color, Ctrl+C and exit", Template, async t =>
    {
        await t.Shows("Click me");
        t.Check(await t.Page.EvaluateAsync<bool>("() => !!term.buffer.active.getLine(term.buffer.active.viewportY + term.rows - 1).getCell(0).isBgRGB()"), "24-bit color");
        await t.Click("Click me"); await t.Shows("Clicked 1 time");
        await t.Click("Click me"); await t.Shows("Clicked 2 time");
        await t.Page.Keyboard.PressAsync("Tab"); await t.Page.Keyboard.PressAsync("Shift+Tab"); await t.Page.Keyboard.PressAsync("Enter");
        await t.Shows("Clicked 3 time");
        await t.Page.Keyboard.PressAsync("Control+c"); await Task.Delay(500);
        t.Check(await t.Result() is null, "still runs after Ctrl+C");
        await t.Click("Exit"); await t.Ends("exit 0");
    }),
    ("Consolonia typing and paste", TextApp, async t =>
    {
        await t.Shows("Text:"); await t.Page.Keyboard.PressAsync("Tab"); await Task.Delay(300);
        await t.Page.Keyboard.TypeAsync("hello"); await t.Shows("Text: hello|");
        await t.Page.Keyboard.PressAsync("Escape"); await Task.Delay(200);
        await t.Page.Keyboard.PressAsync("ArrowLeft"); await t.Page.Keyboard.TypeAsync("X"); await t.Shows("Text: hellXo|");
        await t.Page.Keyboard.PressAsync("End"); await t.Page.EvaluateAsync("() => term.paste(' pasted é 😀 done')"); await t.Shows(" done|");
        t.Check((await t.Screen()).Contains("hellXo pasted é 😀"), "pasted text");
        await t.Page.Keyboard.PressAsync("Backspace"); await t.Shows(" don|");
    }),
    ("Consolonia when nothing answers the ANSI probe", Template, async t =>
    {
        await t.Page.EvaluateAsync("() => { term.parser.registerCsiHandler({ final: 'c' }, () => true); }");
        await t.Shows("Click me");
        t.Check(!await t.Page.EvaluateAsync<bool>("() => !!term.buffer.active.getLine(term.buffer.active.viewportY + term.rows - 1).getCell(0).isBgRGB()"), "falls back to 16 colors");
    }),
    ("Consolonia resize", Template, async t =>
    {
        await t.Shows("Click me");
        foreach (var (width, height) in new[] { (1280, 720), (1900, 1000), (700, 400) })
        {
            await t.Page.SetViewportSizeAsync(width, height);
            // The terminal fills the window, the app paints its last cell, and its content is centred.
            await t.Until("""
                () => {
                  const r = document.querySelector('.xterm-screen').getBoundingClientRect(), b = term.buffer.active;
                  const spare = [innerWidth - r.width, innerHeight - r.height];
                  if (spare.some(p => p < 0) || spare[0] > r.width / term.cols || spare[1] > r.height / term.rows) return false;
                  if (b.getLine(b.viewportY + term.rows - 1).getCell(term.cols - 1).isBgDefault()) return false;
                  for (let y = 0; y < term.rows; y++) {
                    const x = b.getLine(b.viewportY + y).translateToString().indexOf('Welcome to Consolonia!');
                    if (x >= 0) return Math.abs(x + 11 - term.cols / 2) <= 1 && Math.abs(y + 2 - term.rows / 2) <= 1;
                  }
                  return false;
                }
                """, null, $"fills {width}x{height}");
        }
    }),
    ("Published Consolonia package, keyboard only", App("ConsoloniaAppTemplate", "net8.0"), async t =>
    {
        await t.Shows("Click me"); await t.Page.Keyboard.PressAsync("Tab"); await t.Page.Keyboard.PressAsync("Enter"); await t.Shows("Clicked 1 time");
    }),

    ("Tool: dotnetsay", "tool/dotnetsay?arg=hello", async t => { await t.Shows("hello"); await t.Ends("exit 0"); }),
    ("Tool: /tools with args", "tools/dotnetsay?args=this is a test", async t => { await t.Shows("this is a test"); await t.Ends("exit 0"); }),
    ("Tool: pinned version", "tool/dotnetsay.nupkg/2.1.4?arg=pinned", async t => { await t.Shows("pinned"); await t.Ends("exit 0"); }),
    ("Tool: dotnet-outdated", "tool/dotnet-outdated-tool?arg=--help", async t => { await t.Ends("exit 0"); t.Check(t.Output.Contains("Usage"), "help text"); }),
    ("Tool: dotnet-script", "tool/dotnet-script?arg=--version", t => t.Ends("exit 0")),
    ("Tool: csharprepl help", "tool/csharprepl?arg=--help", async t => { await t.Ends("exit 0"); t.Check(!t.Output.Contains("Unable to locate theme"), "theme files"); }),
    // Starts, but compiles nothing without the .NET SDK on disk.
    ("Known failure: Tool csharprepl used", "tool/csharprepl", async t => { await t.Shows(">"); await t.Page.Keyboard.TypeAsync("6 * 7\r"); await t.Shows("Could not determine the .NET SDK"); }),
    // 189 MB, so this also covers partial download.
    ("Known failure: Tool consolonia.gallery", "tool/consolonia.gallery", t => t.Ends("DllNotFoundException: libSkiaSharp")),
    ("Tool: not a tool", "tool/newtonsoft.json", t => t.Ends("is not a .NET tool")),
    ("Tool: no such package", "tool/no-such-package-fauxole", t => t.Ends("nuget.org has no package")),

    // Under a minute of steady input; and allocation on several threads, which crashes the runtime (dotnet/runtime#137903).
    ("soak", Template, async t =>
    {
        await t.Shows("Clicked 0 time"); await t.Page.Keyboard.PressAsync("Tab");
        int presses = 0;
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 25; await Task.Delay(50)) { await t.Page.Keyboard.PressAsync("Enter"); presses++; }
        await t.Shows($"Clicked {presses} time");
    }),
    ("stress", App("Stress") + "&arg=2&arg=weak&arg=6", t => t.Ends("exit 0")),
};

using var server = Process.Start(new ProcessStartInfo("dotnet", ["run", Path.Combine(here, "serve.cs"), "8123"]) { RedirectStandardOutput = true })!;
int failed = 0;
try
{
    while (await server.StandardOutput.ReadLineAsync() is { } line && !line.StartsWith("Ctrl+C")) { }
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await playwright.Chromium.LaunchAsync();
    var chosen = tests.Where(t => t.Name is "soak" or "stress" ? t.Name == filter : t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
    await Parallel.ForEachAsync(chosen, new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (test, _) =>
    {
        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1000, Height = 600 } });
        var tab = new Tab(await context.NewPageAsync());
        var clock = Stopwatch.StartNew();
        try
        {
            await tab.Page.GotoAsync($"{Site}/{test.Address}");
            await test.Test(tab);
            Console.WriteLine($"pass  {test.Name}  ({clock.ElapsedMilliseconds} ms)");
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref failed);
            string screen = Regex.Replace(await tab.Screen(), @"(\s*\n)+", "\n");
            Console.WriteLine($"FAIL  {test.Name}: {e.Message.Split('\n')[0]}\n      result: {await tab.Result() ?? "still running"}\n      errors: {string.Join(" | ", tab.Errors.Take(3))}\n{screen}");
        }
        await tab.Page.ScreenshotAsync(new() { Path = Path.Combine(here, "out", "shots", Regex.Replace(test.Name, @"\W+", "-") + ".png") });
    });
}
finally { server.Kill(entireProcessTree: true); }
Console.WriteLine(failed == 0 ? "All passed" : $"{failed} failed");
return failed == 0 ? 0 : 1;

static string SourcePath([CallerFilePath] string path = "") => path;

sealed class Tab
{
    public IPage Page { get; }
    public List<string> Errors { get; } = [];
    public string Output { get; private set; } = "";

    public Tab(IPage page)
    {
        Page = page;
        page.PageError += (_, e) => Errors.Add(e);
        page.Console += (_, m) => { if (m.Type == "error") Errors.Add(m.Text); };
    }

    public void Check(bool ok, string what) { if (!ok) throw new Exception($"wrong: {what}"); }
    public Task<string?> Result() => Page.EvaluateAsync<string?>("() => state.result");
    public Task<string> Screen() => Page.EvaluateAsync<string>("() => { const b = term.buffer.active; return Array.from({ length: term.rows }, (_, i) => b.getLine(b.viewportY + i)?.translateToString(true) ?? '').join('\\n'); }");
    public Task Prints(string text) => Until("t => state.output.includes(t)", text, $"prints \"{text}\"");
    public Task Shows(string text) => Until("t => { const b = term.buffer.active; for (let i = 0; i < b.length; i++) if (b.getLine(i).translateToString().includes(t)) return true; return false; }", text, $"shows \"{text}\"");

    public async Task Ends(string result)
    {
        await Until("() => state.result !== null", null, "ends");
        Output = await Page.EvaluateAsync<string>("() => state.output");
        Check((await Result())!.Contains(result), $"expected \"{result}\"");
    }

    public async Task Until(string condition, string? argument, string what)
    {
        try { await Page.WaitForFunctionAsync(condition, argument, new() { Timeout = 25000 }); }
        catch (TimeoutException) { throw new Exception($"timed out: {what}"); }
    }

    public async Task Click(string word)
    {
        var at = await Page.EvaluateAsync<float[]>("""
            word => {
              const b = term.buffer.active, r = document.querySelector('.xterm-screen').getBoundingClientRect();
              for (let y = 0; y < term.rows; y++) {
                const x = b.getLine(b.viewportY + y).translateToString().indexOf(word);
                if (x >= 0) return [r.x + (x + 1.5) * r.width / term.cols, r.y + (y + .5) * r.height / term.rows];
              }
            }
            """, word);
        await Page.Mouse.ClickAsync(at[0], at[1]);
    }
}
