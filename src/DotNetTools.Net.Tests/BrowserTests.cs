using System.Diagnostics;
using System.Text.RegularExpressions;
using DotNetTools.Net.LocalWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.Playwright;

[assembly: LevelOfParallelism(3)]

namespace DotNetTools.Net.Tests;

/// <summary>Runs the built site in Chromium. Build it first with src/build.csx.</summary>
[Parallelizable(ParallelScope.All)]
public class BrowserTests
{
    const string Port = "8123", Site = $"http://127.0.0.1:{Port}";
    const string Template = "?app=/apps/ansi/ConsoloniaAppTemplate/ConsoloniaAppTemplate.dll", TextApp = "?app=/apps/ansi/ConsoloniaText/ConsoloniaText.dll";
    const string Gallery = "?app=/apps/ansi/Consolonia.Gallery/Consolonia.Gallery.dll";
    static string App(string name, string framework = "net11.0") => $"?app=/apps/{framework}/{name}/{name}.dll";

    static readonly string Shots = Path.Combine(LocalSite.Artifacts, "shots");
    static WebApplication server = null!;
    static IPlaywright playwright = null!;
    static IBrowser browser = null!;

    static readonly (string Name, string Address, Func<Tab, Task> Test)[] Usual =
    [
        ("Hello", App("Hello") + "&arg=a%20b&arg=ü", async t => { await t.Ends("exit 7"); t.Check(t.Output.Contains("a b") && t.Output.Contains("\\u00FC"), "arguments"); }),
        ("Command line in args", App("Hello") + "&args=this is  \"a test\" %2B1 \"\" \\\"q&arg=x y", async t =>
        {
            await t.Ends("exit 7"); t.Check(t.Output.Contains("""args: ["this","is","a test","\u002B1","","\u0022q","x y"]"""), "arguments");
        }),
        ("ReadKey leaves the page responsive", App("Keys"), async t =>
        {
            await t.Prints("press a key");
            int ticks = await t.Page.EvaluateAsync<int>("() => new Promise(done => { let n = 0; const i = setInterval(() => n++, 10); setTimeout(() => { clearInterval(i); done(n); }, 1000); })");
            t.Check(ticks > 40, $"{ticks} of 100 timer ticks ran while blocked");
            await t.Page.Keyboard.TypeAsync("x"); await t.Prints("name? "); await t.Page.Keyboard.TypeAsync("Bob\r");
            await t.Prints("hi Bob"); await t.Ends("exit 0");
        }),
        ("async Task<int> Main", App("AsyncInt"), async t => { await t.Prints("press a key"); await t.Page.Keyboard.TypeAsync("z"); await t.Ends("exit 3"); }),
        ("Generated async entry point, net10", App("AsyncMain", "net10.0") + "&mode=entry", t => t.Ends("exit 0")),
        ("Known failure: generated async entry point, net11", App("AsyncMain") + "&mode=entry", t => t.Ends("needs the native library")),
        ("Known failure: runtime-async", App("AsyncMain", "rtasync"), t => t.Ends("threw System.InvalidProgramException")),
        ("Threads and blocking waits, net10", App("Limits", "net10.0"), async t => { await t.Prints("press a key"); await t.Page.Keyboard.TypeAsync("k"); await t.Ends("exit 0"); }),
        ("Threads and blocking waits, net11", App("Limits"), async t => { await t.Prints("press a key"); await t.Page.Keyboard.TypeAsync("k"); await t.Ends("exit 0"); }),

        ("FileSystemWatcher", App("Watcher"), async t =>
        {
            await t.Ends("exit 0");
            t.Check(t.Output.Trim() == "Created sub/new.txt\nChanged old.txt\nRenamed old.txt to moved.txt\nDeleted moved.txt\ndone", $"events: {t.Output}");
        }),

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
            // The start of a terminal string that never ends must not swallow typing for good.
            await t.Page.EvaluateAsync("() => term.input('\\x1b]a')"); await Task.Delay(1500);
            await t.Page.Keyboard.TypeAsync("Z"); await t.Shows(" donaZ|"); // Alt+], a, Z
        }),
        // The driver that Consolonia probes for on a system it doesn't know.
        ("AnsiConsole: mouse, color, Ctrl+C and exit", Template + "&os=browser", async t =>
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
        ("AnsiConsole: typing and paste", TextApp + "&os=browser", async t =>
        {
            await t.Shows("Text:"); await t.Page.Keyboard.PressAsync("Tab"); await Task.Delay(300);
            await t.Page.Keyboard.TypeAsync("hello"); await t.Shows("Text: hello|");
            await t.Page.Keyboard.PressAsync("Escape"); await Task.Delay(200);
            await t.Page.Keyboard.PressAsync("ArrowLeft"); await t.Page.Keyboard.TypeAsync("X"); await t.Shows("Text: hellXo|");
            await t.Page.Keyboard.PressAsync("End"); await t.Page.EvaluateAsync("() => term.paste(' pasted é 😀 done')"); await t.Shows(" done|");
            t.Check((await t.Screen()).Contains("hellXo pasted é 😀"), "pasted text");
            await t.Page.Keyboard.PressAsync("Backspace"); await t.Shows(" don|");
            // The start of a terminal string that never ends must not swallow typing for good.
            await t.Page.EvaluateAsync("() => term.input('\\x1b]a')"); await Task.Delay(1500);
            await t.Page.Keyboard.TypeAsync("Z"); await t.Shows(" donZ|");
        }),
        ("AnsiConsole: when nothing answers the ANSI probe", Template + "&os=browser", async t =>
        {
            await t.Page.EvaluateAsync("() => { term.parser.registerCsiHandler({ final: 'c' }, () => true); }");
            await t.Shows("Click me");
            t.Check(!await t.Page.EvaluateAsync<bool>("() => !!term.buffer.active.getLine(term.buffer.active.viewportY + term.rows - 1).getCell(0).isBgRGB()"), "falls back to 16 colors");
        }),
        ("Local gallery, mouse and color", Gallery, async t =>
        {
            await t.Shows("Welcome to Consolonia!");
            t.Check(await t.Page.EvaluateAsync<bool>("() => !!term.buffer.active.getLine(5).getCell(5).isBgRGB()"), "24-bit color");
            await t.ClickCell(4, 4); await t.Shows("ToggleButton"); // the third item, Button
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
                      const box = document.getElementById('terminal').getBoundingClientRect(), spare = [box.width - r.width, box.height - r.height];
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

        // Names that start with Touch get a phone-sized page with a touch screen. The on-screen keyboard itself can't be tested here.
        ("Touch: taps click and leave the keyboard alone", TextApp, async t =>
        {
            await t.Shows("Text:"); t.Check(!await t.Keyboard(), "starts without the keyboard");
            await t.Tap("Click me"); await t.Shows("Clicked 1 time");
            await t.Tap("Text:", 0, -1); await Task.Delay(500); t.Check(!await t.Keyboard(), "a text box leaves it closed");
            await t.Page.Locator("#keyboard").TapAsync(); t.Check(await t.Keyboard(), "the button opens it");
            await t.Page.Keyboard.TypeAsync("hello"); await t.Shows("Text: hello|"); // the text box still has the focus
            await t.Tap("Click me"); await t.Shows("Clicked 2 time"); await Task.Delay(500); t.Check(await t.Keyboard(), "a tap leaves it open");
        }),
        ("Touch: typing in a plain app", App("Keys"), async t =>
        {
            await t.Prints("press a key"); await t.Tap("press"); t.Check(!await t.Keyboard(), "a tap leaves the keyboard closed");
            await t.Page.Locator("#keyboard").TapAsync(); t.Check(await t.Keyboard(), "the button opens it");
            await t.Page.Keyboard.TypeAsync("x"); await t.Prints("name? ");
        }),
        ("Touch: a swipe moves a list with the finger", Gallery, async t =>
        {
            await t.Shows("GradientBrush");
            int from = await t.Row("GradientBrush");
            await t.Swipe("GradientBrush", 0, -6); await Task.Delay(700);
            int moved = from - await t.Row("GradientBrush");
            t.Note = $"the list moved {moved} rows for 6";
            t.Check(moved is >= 4 and <= 8, t.Note);
            t.Check(!await t.Keyboard(), "leaves the keyboard closed");
        }),
        ("Touch: a swipe scrolls the history", "tool/dotnet-outdated-tool?arg=--help", async t =>
        {
            await t.Ends("exit 0"); await Task.Delay(300);
            const string top = "() => term.buffer.active.viewportY";
            int from = await t.Page.EvaluateAsync<int>(top);
            await t.Swipe("--", 0, 5); await Task.Delay(500);
            int moved = from - await t.Page.EvaluateAsync<int>(top);
            t.Check(moved is 4 or 5, $"moved {moved} rows for 5");
        }),
        ("Touch: long press", Template, async t =>
        {
            await t.Shows("Click me"); await t.Page.EvaluateAsync("() => { window.sent = []; term.onData(d => sent.push(d)); }");
            // SGR mouse reports: 0 is the left button, 2 the right one, 32 more a move; M is down and m is up.
            async Task<string> Sent() => Regex.Replace(await t.Page.EvaluateAsync<string>("() => sent.splice(0).join('')"), @"\x1b\[<(\d+);[\d;]+([Mm])", "$1$2 ").Trim();
            await t.Tap("Click me", hold: 700); await Task.Delay(100);
            string sent = await Sent(); t.Check(sent == "35M 2M 2m", $"right-clicks: {sent}");
            await t.Swipe("Click me", 4, 3, hold: 700); await Task.Delay(100);
            sent = await Sent(); t.Check(Regex.IsMatch(sent, "^35M 0M (32M )+0m$"), $"drags: {sent}");
        }),
        ("Touch: hold and drag a splitter", Gallery, async t =>
        {
            await t.OpenPage("GridSplitter", "┼");
            async Task<(int X, int Y)> Cross() { int y = await t.Row("┼"); return ((await t.Screen()).Split('\n')[y].IndexOf('┼'), y); }
            var start = await Cross();
            await t.Swipe("┼", 10, 0, hold: 700, left: 1, up: 5); await Task.Delay(700); var across = await Cross();
            t.Check(across.X - start.X is >= 9 and <= 11 && across.Y == start.Y, $"sideways, from {start} to {across}");
            await t.Swipe("┼", 0, 5, hold: 700, left: 5); await Task.Delay(700); var down = await Cross();
            t.Check(down.Y - start.Y is >= 4 and <= 6 && down.X == across.X, $"down, from {across} to {down}");
        }),
        ("Touch: hold and drag a slider", Gallery, async t =>
        {
            await t.OpenPage("Slider", "🠷");
            async Task<int> Thumb() => (await t.Screen()).Split('\n').First(l => l.Contains("🠷")).IndexOf("🠷");
            int from = await Thumb(); await t.Swipe("🠷", 20, 0, hold: 700, left: 1); await Task.Delay(700);
            int moved = await Thumb() - from; t.Check(moved is >= 17 and <= 22, $"moved {moved} columns for 20");
        }),
        ("Touch: hold and drag selects text", Gallery, async t =>
        {
            await t.OpenPage("TextBox", "Lorem ipsum");
            const string color = "() => { const b = term.buffer.active; for (let y = 0; y < term.rows; y++) { const l = b.getLine(b.viewportY + y), x = l.translateToString().indexOf('Lorem'); if (x >= 0) return l.getCell(x + 6).getBgColor(); } }";
            int before = await t.Page.EvaluateAsync<int>(color);
            await t.Swipe("Lorem", 12, 0, hold: 700); await Task.Delay(700);
            t.Check(await t.Page.EvaluateAsync<int>(color) != before, "the text is highlighted");
            await t.Page.Keyboard.TypeAsync("Z"); await t.Shows("LZ"); // what was selected is replaced
        }),
        ("Touch: a sideways swipe scrolls sideways", Gallery, async t =>
        {
            await t.OpenPage("ScrollViewer", "Bill Ames");
            await t.Page.SetViewportSizeAsync(700, 768); await Task.Delay(1000); // too narrow for the picture
            async Task<int> Column() => (await t.Screen()).Split('\n').First(l => l.Contains("Ames")).IndexOf("Ames");
            int from = await Column(), row = await t.Row("Ames");
            await t.Swipe("Ames", -9, 0, left: -15); await Task.Delay(700);
            int moved = from - await Column();
            t.Note = $"moved {moved} columns for 9";
            t.Check(moved is >= 1 and <= 12 && await t.Row("Ames") == row, t.Note);
        }),
        ("Touch: hold and drag a message box", Gallery, async t =>
        {
            await t.OpenPage("MessageBox", "Show Ok/Cancel"); await t.Tap("Show Ok/Cancel"); await t.Shows("Cancel Message box"); await Task.Delay(500);
            async Task<(int X, int Y)> Title() { int y = await t.Row("Message box"); return ((await t.Screen()).Split('\n')[y].IndexOf("Message box"), y); }
            var from = await Title(); await t.Swipe("Message box", 8, 6, hold: 700); await Task.Delay(700); var to = await Title();
            t.Check(to.X - from.X is >= 7 and <= 9 && to.Y - from.Y is >= 5 and <= 7, $"from {from} to {to}");
        }),
        ("Touch: keyboard button", Template, async t =>
        {
            await t.Shows("Click me");
            // Stands in for the keyboard, which takes away part of the visible page.
            await t.Page.EvaluateAsync("""
                () => {
                  window.up = false;
                  Object.defineProperty(visualViewport, 'height', { get: () => innerHeight - (up ? 300 : 0) });
                  window.show = value => { up = value; visualViewport.dispatchEvent(new Event('resize')); };
                }
                """);
            await t.Page.EvaluateAsync("() => { window.asked = []; for (const what of ['show', 'hide']) navigator.virtualKeyboard[what] = () => asked.push(what); }");
            var button = t.Page.Locator("#keyboard");
            async Task Is(bool open, string what) => t.Check(await t.Keyboard() == open && await button.GetAttributeAsync("aria-pressed") == (open ? "true" : "false"), what);
            await button.TapAsync(); await Is(true, "opens"); await t.Page.EvaluateAsync("() => show(true)"); await Is(true, "stays open");
            await button.TapAsync(); await t.Page.EvaluateAsync("() => show(false)"); await Is(false, "closes");
            string asked = await t.Page.EvaluateAsync<string>("() => asked.join()"); t.Check(asked == "show,hide", $"asks the browser: {asked}");
            // The visitor closes it: Android only takes the keyboard away, iPhones also the focus.
            foreach (string close in new[] { "() => show(false)", "() => { term.textarea.blur(); show(false); }" })
            {
                await button.TapAsync(); await t.Page.EvaluateAsync("() => show(true)"); await Is(true, "opens again");
                await t.Page.EvaluateAsync(close); await t.Tap("Click me"); await Task.Delay(200); await Is(false, $"stays closed after {close}");
            }
            await t.Shows("Clicked 2 time");
        }),

        ("Tool: dotnetsay", "tool/dotnetsay?arg=hello", async t => { await t.Shows("hello"); await t.Ends("exit 0"); }),
        ("Tool: /tools with args", "tools/dotnetsay?args=this is a test", async t => { await t.Shows("this is a test"); await t.Ends("exit 0"); }),
        ("Tool: pinned version", "tool/dotnetsay.nupkg/2.1.4?arg=pinned", async t => { await t.Shows("pinned"); await t.Ends("exit 0"); }),
        ("Tool: dotnet-outdated", "tool/dotnet-outdated-tool?arg=--help", async t => { await t.Ends("exit 0"); t.Check(t.Output.Contains("Usage"), "help text"); }),
        ("Tool: dotnet-script", "tool/dotnet-script?arg=--version", t => t.Ends("exit 0")),
        ("Tool: csharprepl help", "tool/csharprepl?arg=--help", async t => { await t.Ends("exit 0"); t.Check(!t.Output.Contains("Unable to locate theme"), "theme files"); }),
        // Starts, but compiles nothing without the .NET SDK on disk.
        ("Known failure: Tool csharprepl used", "tool/csharprepl", async t => { await t.Shows(">"); await t.Page.Keyboard.TypeAsync("6 * 7\r"); await t.Shows("Could not determine the .NET SDK"); }),
        // 189 MB, so this also covers partial download. It needs Skia, which the host supplies.
        ("Tool: consolonia.gallery", "tools/consolonia.gallery", async t =>
        {
            await t.Shows("Welcome to Consolonia!");
            t.Check(await t.Page.EvaluateAsync<bool>("() => !!term.buffer.active.getLine(5).getCell(5).isBgRGB()"), "24-bit color");
            await t.Click("Button"); await t.Shows("Default Button"); // the mouse opens a page, and the keyboard the next one
            await t.Page.Keyboard.PressAsync("ArrowDown");
            await t.Until("() => [...Array(term.rows).keys()].every(y => !term.buffer.active.getLine(term.buffer.active.viewportY + y).translateToString().includes('Default Button'))", null, "the arrow key opens the next page");
            await Task.Delay(1500);
            t.Check(await t.Result() is null, "still runs");
            // Mouse pointer shapes, OSC 22: Consolonia asks which there are, then sets the arrow itself.
            await t.Until("() => term.element.style.cursor === 'default'", null, "Consolonia sets the pointer");
            await t.Page.EvaluateAsync("() => term.write('\\x1b]22;pointer\\x1b\\\\')");
            await t.Until("() => getComputedStyle(term.element).cursor === 'pointer'", null, "shows a hand");
        }),
        // Terminal.Gui 1 drives the Windows console through kernel32.
        ("Tool: notepad.tui", "tools/notepad.tui", async t =>
        {
            await t.Shows("File  Edit"); await Task.Delay(500);
            await t.Page.Keyboard.TypeAsync("Hello, 1+1=2?"); await t.Shows("Hello, 1+1=2?");
            await t.Page.Keyboard.PressAsync("Control+a"); await t.Page.Keyboard.PressAsync("Control+c");
            await t.Page.Keyboard.PressAsync("End"); await t.Page.Keyboard.PressAsync("Control+v"); await t.Shows("Hello, 1+1=2?Hello, 1+1=2?");
            await t.Click("Edit"); await t.Shows("│ Undo "); await t.Page.Keyboard.PressAsync("Escape"); await Task.Delay(300);
            await t.Click("File"); await t.Shows("Quit"); await t.Click("Quit"); await t.Shows("Don't Save"); await t.Click("Don't"); await t.Ends("exit 0");
        }),
        ("Tool: not a tool", "tool/newtonsoft.json", t => t.Ends("is not a .NET tool")),
        ("Tool: no such package", "tool/no-such-package-dotnettools", t => t.Ends("nuget.org has no package")),
    ];

    static readonly (string Name, string Address, Func<Tab, Task> Test)[] Slow =
    [
        // Under a minute of steady input; and allocation on several threads, which crashes the runtime (dotnet/runtime#137903).
        ("soak", Template, async t =>
        {
            await t.Shows("Clicked 0 time"); await t.Page.Keyboard.PressAsync("Tab");
            int presses = 0;
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 25; await Task.Delay(50)) { await t.Page.Keyboard.PressAsync("Enter"); presses++; }
            await t.Shows($"Clicked {presses} time");
        }),
        ("pages 1", Gallery, EveryPage), ("pages 2", Gallery, EveryPage), ("pages 3", Gallery, EveryPage),
        ("starts 1", "", ManyStarts), ("starts 2", "", ManyStarts), ("starts 3", "", ManyStarts),
        ("stress", App("Stress") + "&arg=2&arg=weak&arg=6", t => t.Ends("exit 0")),
    ];

    static IEnumerable<TestCaseData> UsualCases => Usual.Select(t => new TestCaseData(t.Name).SetName(t.Name));
    static IEnumerable<TestCaseData> SlowCases => Slow.Select(t => new TestCaseData(t.Name).SetName(t.Name).SetCategory(t.Name.Split(' ')[0]));

    [OneTimeSetUp]
    public async Task Start()
    {
        Microsoft.Playwright.Program.Main(["install", "chromium"]);
        server = await LocalSite.StartAsync(Port);
        playwright = await Playwright.CreateAsync();
        browser = await playwright.Chromium.LaunchAsync();
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        if (browser is not null) await browser.DisposeAsync();
        playwright?.Dispose();
        if (server is not null) await server.DisposeAsync();
    }

    [TestCaseSource(nameof(UsualCases))]
    public Task Browser(string name) => Run(Usual.Single(t => t.Name == name));

    // One category at a time: dotnet test --filter TestCategory=pages
    [Explicit, TestCaseSource(nameof(SlowCases))]
    public Task Long(string name) => Run(Slow.Single(t => t.Name == name));

    static async Task Run((string Name, string Address, Func<Tab, Task> Test) test)
    {
        // Those apps use a local Consolonia build, which build.csx skips when there is none.
        if (test.Address.Contains("/apps/ansi/") && !Directory.Exists(Path.Combine(LocalSite.Artifacts, "apps", "ansi"))) Assert.Ignore("needs a local Consolonia build");
        await using var context = await browser.NewContextAsync(test.Name.StartsWith("Touch")
            ? new() { ViewportSize = new() { Width = 390, Height = 700 }, HasTouch = true, IsMobile = true }
            : new() { ViewportSize = new() { Width = 1000, Height = 600 } });
        var tab = new Tab(await context.NewPageAsync());
        try
        {
            await tab.Page.GotoAsync($"{Site}/{test.Address}");
            await test.Test(tab);
            if (tab.Note != "") TestContext.Out.WriteLine(tab.Note);
        }
        catch (Exception e)
        {
            string screen = Regex.Replace(await tab.Screen(), @"(\s*\n)+", "\n");
            Assert.Fail($"{e.Message.Split('\n')[0]}\n      result: {await tab.Result() ?? "still running"}\n      errors: {string.Join(" | ", tab.Errors.Take(40))}\n      last output: {await tab.Page.EvaluateAsync<string>("() => JSON.stringify(state.output.slice(-200))")}\n{screen}");
        }
        finally
        {
            await tab.Page.ScreenshotAsync(new() { Path = Path.Combine(Shots, Regex.Replace(test.Name, @"\W+", "-") + ".png") });
        }
    }

    // Clicks every item in the gallery's list, scrolling it with the wheel, and counts the pages that changed the screen.
    static async Task EveryPage(Tab t)
    {
        await t.Shows("Welcome to Consolonia!");
        var seen = new HashSet<string>();
        var unopened = new List<string>();
        var times = new List<(long Ms, string Name)>();
        for (int found = -1; found < seen.Count;)
        {
            found = seen.Count;
            string[] rows = (await t.Screen()).Split('\n');
            for (int y = 2; y < rows.Length - 1; y++)
            {
                string name = rows[y].Length > 22 ? rows[y][2..21].Trim() : "";
                if (name == "" || !seen.Add(name)) continue;
                string before = await t.Screen();
                await t.ClickCell(4, y);
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 10000 && await t.Screen() == before) await Task.Delay(50);
                if (await t.Screen() == before) unopened.Add(name); else times.Add((clock.ElapsedMilliseconds, name));
                await Task.Delay(200);
                t.Check(await t.Result() is null && t.Errors.Count == 0, $"stopped at {name}, page {seen.Count}");
            }
            await t.Page.Mouse.WheelAsync(0, 2000);
            await Task.Delay(700);
        }
        // The first item, Welcome, is already open.
        t.Check(seen.Count > 35 && unopened.All(n => n == "Welcome"), $"of {seen.Count} pages these did not open: {string.Join(", ", unopened)}");
        t.Note = $"{seen.Count} pages, typically {times.Order().ElementAt(times.Count / 2).Ms} ms, slowest {string.Join(", ", times.OrderDescending().Take(3))}";
    }

    // Loads a Consolonia app over and over, to catch a start that hangs.
    static async Task ManyStarts(Tab t)
    {
        int good = 0, bad = 0;
        var notes = new List<string>();
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 60;)
        {
            await t.Page.GotoAsync($"{Site}/{Template}");
            try
            {
                await t.Page.WaitForFunctionAsync("() => { const b = window.term?.buffer.active; if (b) for (let i = 0; i < b.length; i++) if (b.getLine(i).translateToString().includes('Click me')) return true; return false; }", null, new() { Timeout = 12000 });
                good++;
            }
            catch (TimeoutException)
            {
                bad++;
                notes.Add($"output {await t.Page.EvaluateAsync<string>("() => JSON.stringify(window.state?.output?.slice(-160)) + ' result ' + window.state?.result")} errors {string.Join(" | ", t.Errors)}");
            }
        }
        t.Check(bad == 0, $"{bad} of {good + bad} starts hung: {string.Join(" ## ", notes)}");
        t.Note = $"{good} starts";
    }
}

sealed class Tab
{
    public IPage Page { get; }
    public List<string> Errors { get; } = [];
    public string Output { get; private set; } = "";
    public string Note { get; set; } = "";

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

    public async Task ClickCell(int x, int y)
    {
        var at = await Page.EvaluateAsync<float[]>("c => { const r = document.querySelector('.xterm-screen').getBoundingClientRect(); return [r.x + (c[0] + .5) * r.width / term.cols, r.y + (c[1] + .5) * r.height / term.rows]; }", new[] { x, y });
        await Page.Mouse.ClickAsync(at[0], at[1]);
    }

    public async Task Click(string word)
    {
        var at = await Find(word, 1, 0);
        await Page.Mouse.ClickAsync(at[0], at[1]);
    }

    public Task<bool> Keyboard() => Page.EvaluateAsync<bool>("() => term.textarea.inputMode === 'text' && document.activeElement === term.textarea");
    public async Task<int> Row(string word) => (await Screen()).Split('\n').ToList().FindIndex(l => l.Contains(word));

    public Task Tap(string word, int right = 1, int down = 0, int hold = 80) => Touch(word, right, down, 0, 0, hold);
    /// <summary>Moves a finger that starts on a word, or a number of cells left of it or above, and rests before lifting it.</summary>
    public Task Swipe(string word, int right, int down, int hold = 0, int left = 0, int up = 0) => Touch(word, 1 - left, -up, right, down, hold);

    /// <summary>Opens a page of the gallery at the size of a tablet.</summary>
    public async Task OpenPage(string name, string shows)
    {
        await Page.SetViewportSizeAsync(1024, 768); await Shows("Welcome to Consolonia!");
        for (int i = 0; i < 4 && await Row(name) < 0; i++) { await Page.Mouse.MoveAsync(80, 400); await Page.Mouse.WheelAsync(0, 400); await Task.Delay(500); }
        await Tap(name); await Shows(shows); await Task.Delay(500);
    }

    async Task Touch(string word, int x, int y, int right, int down, int hold)
    {
        var from = await Find(word, x, y); var to = await Find(word, x + right, y + down);
        var devtools = await Page.Context.NewCDPSessionAsync(Page);
        Task Send(string type, params object[] points) => devtools.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = type, ["touchPoints"] = points });
        object At(float part) => new { x = from[0] + (to[0] - from[0]) * part, y = from[1] + (to[1] - from[1]) * part };
        await Send("touchStart", At(0));
        await Task.Delay(hold);
        if (right != 0 || down != 0)
        {
            for (int i = 1; i <= 10; i++) { await Send("touchMove", At(i / 10f)); await Task.Delay(16); }
            await Task.Delay(200); // no coasting
        }
        await Send("touchEnd");
    }

    async Task<float[]> Find(string word, int right, int down) => await Page.EvaluateAsync<float[]?>("""
        ([word, right, down]) => {
          const b = term.buffer.active, r = document.querySelector('.xterm-screen').getBoundingClientRect();
          for (let y = 0; y < term.rows; y++) {
            const x = b.getLine(b.viewportY + y).translateToString().indexOf(word);
            if (x >= 0) return [r.x + (x + right + .5) * r.width / term.cols, r.y + (y + down + .5) * r.height / term.rows];
          }
          return null;
        }
        """, new object[] { word, right, down }) ?? throw new Exception($"not on the screen: {word}");
}
