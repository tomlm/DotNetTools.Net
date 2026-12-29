# Phase 0 findings

2026-12-28. .NET SDK 11.0.100, Mono browser-wasm runtime pack 11.0.1, headless
Chromium (Playwright 1.64.1), Windows 11. Code: `src`.

**Verdict: viable.** On the single-threaded runtime, unmodified sync and async
console apps run, but apps that create threads or block on unfinished tasks do
not. On .NET's experimental multithreaded runtime those work too, including an
unmodified Consolonia app, but an open runtime bug can crash the page. See
"Multithreaded runtime". Sections 1 to 4 describe the single-threaded host.

| Question | Answer |
|---|---|
| 1. Load and run an unseen console DLL | Yes |
| 2a. Replace `System.Console.dll` in the bundle | Yes |
| 2b. Rewrite references with Mono.Cecil | Not needed, not tried |
| 3. Blocking `ReadKey` without freezing the UI | Yes |
| 4. `async Task Main` through the generated entry point | No |
| 4. `async Task Main` by finding and awaiting the real `Main` | Yes |

Test apps are plain `Microsoft.NET.Sdk` projects with no reference to this repo.
Each was published for net10.0 and net11.0, with the same outcome on both except
where noted.

## 1. Loading

`AssemblyLoadContext.Default.LoadFromStream` plus `EntryPoint.Invoke` works.
Arguments (including non-ASCII) and exit codes came through. `System.Text.Json`
worked in the untrimmed host.

## 2. Replacing System.Console

- The shipped assembly is `System.Console, Version=11.0.0.0,
  PublicKeyToken=b03f5f7f11d50a3a`. We match it by public-signing with the public
  key read from the shipped DLL. No private key is needed.
- An unsigned replacement (`PublicKeyToken=null`) also loaded. Mono did not
  enforce the token here. Keep signing anyway: it is free and matches the original.
- There is no reference cycle: `System.Runtime.InteropServices.JavaScript`
  references only `System.Private.CoreLib`, so our console can use `[JSImport]`.
- Baseline: with the stock assembly, output goes to the browser console and
  `ReadKey` throws `PlatformNotSupportedException` from `ConsolePal.ReadKey`.

Build traps:

- Swap the DLL in both `RuntimePackAsset` and `ReferenceCopyLocalPaths`. Changing
  only the first silently ships the stock DLL.
- Incremental publish can keep a stale `System.Console`. Build hosts clean.
- Setting `RunAOTCompilation` explicitly, even to `false`, forces a native relink.

The first spike console (`FakeConsole`) implements only the members the test apps use.

### Console built from upstream source

`SourceConsole` compiles 20 files from dotnet/runtime tag `v11.0.1`, downloaded at
build time, with our own `ConsolePal.Xterm.cs`. It has the full public API and
passes the same app tests. No upstream file is edited. Notes:

- `SR` (error strings) is generated in the runtime repo, so we supply a small one.
- `Console.cs` registers Ctrl+C through `PosixSignalRegistration`, which throws in a
  browser. We declare an internal type with that name, which the compiler prefers.
  Ctrl+C handling compiles but has not been tested.
- `KeyParser.cs` from the Unix layer is reused to decode escape sequences.
- The download does not check file hashes yet.

## 3. Blocking input

`ReadKey` calls a synchronous `[JSImport]` that sits in `Atomics.wait` on a
SharedArrayBuffer. During a one second block, a 10 ms timer on the UI thread
fired 99 to 101 times across runs, so the UI was not blocked. Output written
before the block was displayed during it. `ReadLine` works the same way.

While the worker is blocked, nothing else in the app runs. A `Task.Run` started
before `ReadKey` did not run until the app next awaited.

## 4. Async Main

The generated entry point fails as soon as `Main` really suspends:

- net10.0 app: `System.PlatformNotSupportedException: Arg_PlatformNotSupported`
  at `RuntimeFeature.ThrowIfMultithreadingIsNotSupported`, from
  `Task.SpinThenBlockingWait`.
- net11.0 app: `System.DllNotFoundException: QCall` at
  `AsyncHelpers.HandleAsyncEntryPoint`. The .NET 11 compiler emits a call to this
  helper, and it does not work on Mono browser-wasm.

The fix is to read the entry point's IL, take the method it calls first, and
await that if it returns a `Task`. This handled `Task Main(string[])` and
top-level statements returning `Task<int>`, including the exit code.

## What does not work

| Code in the app | Result |
|---|---|
| `new Thread(...).Start()` | `PlatformNotSupportedException` |
| `Task.Delay(50).Wait()`, `Task.Run(...).Result` | `PlatformNotSupportedException` |
| Compiled with `runtime-async=on` | `InvalidProgramException` |
| `Thread.Sleep` | Works; blocks the worker |

The first two are limits of the single-threaded runtime, not of our console, and
the async `Main` fix does not help with them. The host can only report them clearly.

Runtime-async is off by default for net11.0: the default build's `Main` lacks the
0x2000 async flag. If a later SDK turns it on, apps built with it will fail on Mono.

## Size and startup

| | |
|---|---|
| Runtime files fetched | 187 |
| Brotli, over the wire | 7.6 MB |
| Uncompressed | 25.8 MB |
| Navigation to runtime ready | 906 ms median (815 to 1230) |
| Navigation to first app output | 975 ms median (883 to 1315) |

A later run on the same machine measured 472 ms and 516 ms, so treat these as rough.

Five runs, each in a new browser context, from a server on the same machine.
Real networks add download time: 7.6 MB is about 6 s at 10 Mbit/s. Sizes exclude
xterm.js and the page's own scripts.

## Not tested

- Firefox and Safari.
- Apps built for a newer .NET than the host. (A net8.0 app with about 20 dependency
  DLLs loaded correctly, using its `deps.json`.)
- Most of the console API in `SourceConsole`: colors, cursor keys, resize, Ctrl+C.
- The CoreCLR browser-wasm runtime. The 11.0.1 pack is installed, but the SDK
  defaults to Mono (`UseMonoRuntime=true`). It might handle runtime-async.

## Consolonia

The Consolonia template app (net8.0, Consolonia 12.1.4.15) was copied in and built
unchanged. **It loads but does not start.**

It picks `DefaultNetConsole`, which uses only the `System.Console` API. No P/Invoke
was reached. Our console served its setup calls (size, colors, cursor position,
clear). It then failed creating the main window:

    System.PlatformNotSupportedException: Arg_PlatformNotSupported
       at System.Threading.Thread.Start()
       at Avalonia.Rendering.SleepLoopRenderTimer.set_Tick(Action`1 value)
       ...
       at Consolonia.Core.Infrastructure.ConsoleWindowImpl..ctor()

From reading the source, fixing that would expose two more blockers:

- The dispatcher runs a blocking loop inside `StartWithConsoleLifetime`.
- `DefaultNetConsole` reads keys on a pool thread that blocks in `ReadKey`, and a
  second one waits on a `ManualResetEvent`.

This host cannot fix any of these by changing `System.Console`.

`Consolonia.Browser` (Consolonia.Labs) already solves the same problem with a
single-threaded dispatcher and render timer. But the app must call
`StartBrowserConsoleAsync`, and it talks to xterm.js through page globals, which a
worker cannot reach.

That made changing Consolonia or using threads the only ways forward. The threaded
runtime was chosen, and it works.

## Multithreaded runtime

Host built with `WasmEnableThreads=true` (Mono multithreaded pack 11.0.1). The app
runs on its own thread, so blocking calls just block. `ReadKey` waits on a managed
lock and the page delivers input through an asynchronous `[JSExport]`. The input
ring and `Atomics.wait` are not needed. COOP/COEP headers still are.

| Case | Single-threaded | Multithreaded |
|---|---|---|
| `new Thread`, `.Wait()`, `.Result` | Throws | Works |
| Background task during `ReadKey` | Stalls | Runs |
| net10.0 generated async entry point | Throws | Works |
| net11.0 generated async entry point | `DllNotFoundException: QCall` | Same; still needs the real-`Main` fix |
| App compiled with runtime-async | `InvalidProgramException` | Same |
| Consolonia template app, unmodified | Fails at startup | Works |

Consolonia soak: three pages at once, 25 seconds, 407 key presses each. Every press
was counted and each app exited with code 0. It is limited to 16 colors, because
`DefaultNetConsole` uses `ConsoleColor`. Mouse input was not tested, and that driver
has no code for it.

### Mouse and true color: a change in Consolonia

`DefaultNetConsole` never turns on mouse reporting and cannot decode it. The fix is in
the Consolonia repo (pull request 784): `AnsiConsole`, a driver
that uses only .NET, and `AnsiConsoleInput`, its decoder. On an unknown platform
`UseAutoDetectedConsole` sends a device attributes request, uses `AnsiConsole` if the
terminal answers within 500 ms, and otherwise uses `DefaultNetConsole` as before. It
has no browser-specific code.

Tested in the browser with `BrowserTests.cs`, by copying locally built Consolonia DLLs
over those of a published app: clicks, typing, paste, Esc, arrow keys, Shift+Tab,
Ctrl+C, 24-bit color, exit, and the fallback when the probe gets no answer. Resizing
takes 0.2 to 0.4 s instead of about 1.4 s. Not tested in the browser: drag, wheel and
clipboard copy.

`AnsiConsole` also runs on Linux, though Consolonia still picks `CursesConsole` there.
It was compared with that driver through a simulated terminal and in tmux; the scripts were in
`spikes/linux-input`, since deleted (see the git history). Not tested: macOS, SSH, a bare Linux
console, and real Kitty or xterm.

### Known runtime bugs

- **Heap corruption, dotnet/runtime#137903, open.** Two threads allocating
  finalizable objects (including `WeakReference`) at once crash the runtime with
  `RuntimeError: memory access out of bounds`. Reproduced here in 3 of 3 runs of
  `apps/Stress`. Controls survived: one thread with `WeakReference`, and two threads
  without. We cannot work around this. Any app with busy threads is exposed.
- **Threads that never start, dotnet/runtime#136492, open.** A thread without a
  pre-created worker hangs. We set `pthreadPoolInitialSize` to 20, which caps how
  many threads an app can have. What happens past the cap was not tested.

Microsoft describes this threading support as experimental.

## .NET tools from nuget.org

`/tools/<package>`, optionally with `.nupkg` and `/<version>`, downloads a .NET tool
package and runs its command. `?args=this is "a test"` is its command line; `&arg=` adds one
argument as it is. nuget.org allows requests from
any origin, so no server of ours is involved. The loader is `Host/ToolPackage.cs`.

- It takes the newest `any` build the runtime can run. Newer packages only point to one
  package per platform; it follows the pointer to the `any` one.
- Packages over 32 MB are read piece by piece with range requests, which need
  `cache: no-store`: without it Chromium answered one with status 200.
- The tool's other files go in an in-memory folder next to the program.
- `Environment.GetCommandLineArgs` is empty unless the page calls `runMain`, and
  `System.CommandLine` crashes on that.

| Tool | Result |
|---|---|
| `dotnetsay`, `dotnet-outdated-tool --help`, `dotnet-script --version`, `csharprepl --help` | Work |
| `csharprepl`, interactively | Starts, but needs the .NET SDK on disk to compile |
| `consolonia.gallery` 12.1.4.22 | Works, with mouse, 24-bit color and images, on its Windows driver |

### Every app is told that it is on Windows

Console libraries know two systems. On Unix they need `libc` or ncurses. On Windows they turn on ANSI and call a
few dozen `kernel32` and `user32` functions, which `Win32.cs` in ConsolePal supplies in C#, on xterm.js. `SayWindows`
in `Program.cs` therefore changes these answers. No app's code is changed.

- `Environment.OSVersion`: sets a private field.
- `OperatingSystem.IsWindows()`: compiled into the core library as `false`. The method's entry in the library's
  metadata, in memory, is pointed at the body of `IsBrowser()`, which returns `true`.
- `RuntimeInformation.IsOSPlatform`: compares with the text `BROWSER`, which is overwritten with `WINDOWS`.
- `WT_SESSION` is set and the console window has Windows Terminal's class name, so apps choose ANSI output.

This must happen before anything else runs. The runtime keeps using a method that it has already compiled: when the
change came after the download, some callers still got `false`. It relies on how .NET 11.0.1 stores these, so check it with
each runtime update; the tests for Consolonia and `notepad.tui` fail if it breaks.

| App | Result |
|---|---|
| `consolonia.gallery` 12.1.4.22 | Mouse, 24-bit color, resizing and images |
| `notepad.tui` (Terminal.Gui 1) | Typing, menus, mouse, copy and paste inside the app |
| `editdotnet` 12.1.4.306 | Fails: Avalonia's developer tools call `Process.GetCurrentProcess()` |
| `lazydotide` 0.1.5 (SharpConsoleUI) | Black screen. It gets past its shell pane, for which `Win32.cs` has a program that only prints a message, and then never draws. Cause unknown |

Consolonia now uses its Windows driver here. `?os=browser` in the address leaves .NET's own answers, and the tests
for Consolonia's `AnsiConsole` and its fallback use that.

### Apps that locked up while starting

A local app was fetched with all its DLLs at once. The gallery then stopped during startup in 4 of 8 loads: before its first
output, or after clearing the screen. With 40 threads created in advance instead of 20 it was 0 of 8, and with one download at a
time and 20 threads 0 of 20. So the downloads probably used up the threads that the app then waited for. Packages from
nuget.org are one download, and the published gallery never stopped (0 of 8). An app that needs more than the remaining
threads would still stop, without an error.

### Mouse pointer shapes

xterm.js has no support for OSC 22, so `main.js` handles it: it sets the CSS cursor, and answers which shapes exist.

### Images and display scaling

With display scaling a cell could be 8.67 pixels wide. Apps are told whole pixels, so their images came out too narrow and left
debris. `wholeCells` in `main.js` picks a font size and padding that make cells whole. Checked in Chrome at 125% and 150%.
Playwright's `DeviceScaleFactor` draws WebGL text at the wrong size; use `--force-device-scale-factor` to test this.

### Replacing more of .NET

`src/RuntimeLibrary.targets` builds a replacement for one of .NET's own libraries from pinned
sources plus our platform layer. `System.Console` was the first. `FileSystemWatcher`, which
throws in the browser, is the second: ours compares snapshots of the folder every half second.
With it `lazydotide` 0.1.5 gets past its `FileWatcher` and then needs `libc` for raw mode
(`SharpConsoleUI.Drivers.Input.TerminalRawMode`). `Process` still throws.

### Supplying native functions in C#

Used for the Windows console (above). First tried with `libc` and ncurses, which were dropped. An app
loaded at runtime can call native functions that the host writes in C#:

- The runtime looks native functions up by library name in a table made when the site is built.
  A `DllImport` in the host puts a function in it, and a `NativeFileReference` named after the
  library makes the library known, as does adding its name to `_WasmPInvokeModules`. The runtime
  turns `libc` into `libc.so` before it looks. Names are case-sensitive.
- A small struct passed by value arrives as an address, and a returned one is an address passed first.
- The table maps the name `isatty` to the C symbol `isatty`. Compiling it with
  `-Disatty=our_isatty` (`EmccExtraCFlags`) points it at a C# method marked
  `[UnmanagedCallersOnly(EntryPoint = "our_isatty")]`.
- Apps' `ref` and string parameters need the `marshal-ilgen` component. The build links it only
  if it sees a need, and it can't see the apps'. Without it such a call aborts the runtime.
- The functions are fixed when the site is built.

With 14 `libc` functions on our console the browser tests still passed, and `lazydotide` got past
`libc`. It then failed on `PosixSignalRegistration`, and it also starts other programs and uses
native libraries for git and syntax highlighting.

We wrote ncurses for Terminal.Gui 1 the same way, but it never ran. Terminal.Gui first checks
`Environment.OSVersion`, which says `Other` in a browser. Saying `Unix` made Consolonia pick its
own curses driver and fail, and `notepad.tui` still failed at the same step, for a reason we
did not find. Terminal.Gui also needs `bash` to start, and we decided against replacing `Process`.

### Skia

The host links SkiaSharp 4.159 and HarfBuzzSharp 15 into the multithreaded runtime.
Avalonia 12 apps bring SkiaSharp 3, which has no build for .NET 11's Emscripten; the
host's managed copy is found first, so apps get version 4 unchanged. This adds 2.4 MB
(8.2 to 10.6 MB brotli) and about 2 minutes to a clean host build.

`dotnet test --filter TestCategory=pages` opens every page of the locally built gallery in three tabs
at once: no crash. Pages typically open in about 0.25 s; AutoCompleteBox takes about 6 s
and Calendar about 4.5 s, with three tabs competing.

**Unexplained:** two Consolonia starts have failed on their own. One hung with no error. In
the other the app started to load and then died with `FileNotFoundException: Could not load
file or assembly 'System.Net.Http, Version=11.0.0.0'`, although the site ships it. That makes a
loading race in the experimental threaded runtime likely, but it is not proven. Neither came
back in 81 starts by `TestCategory=starts` or in several more full test runs.

A later hang of the gallery stopped right after Consolonia's queries for pointer shapes, terminal
version and device attributes, so it may have been waiting for the terminal's answer. Tools
(`dotnet-script`, `csharprepl`, and a package that is not a tool) have hung too, before any output.

Any link can make the page run any package, so the host must be on an origin of its own.

## Reproduce

The single-threaded host, the first spike console (`FakeConsole`) and their Node tests
produced the single-threaded results above and have been removed.

In `src`: `dotnet script build.csx` (about 2 minutes) publishes the site to `artifacts/site` and the
test apps to `artifacts/apps`; `-SiteOnly` builds just the site. It uses the Consolonia repo
next to this one if there is one, and tests that need it are skipped otherwise. Then:

- `dotnet run --project DotNetTools.Net.LocalWeb` serves it at http://127.0.0.1:8080.
- `dotnet test DotNetTools.Net.Tests` runs the browser tests. Slow ones run only when named:
  `--filter TestCategory=pages` (or `soak`, `starts`, `stress`).

`.github/workflows/deploy.yml` builds, tests and publishes to Azure Static Web Apps when started
by hand. It needs the secret `AZURE_STATIC_WEB_APPS_API_TOKEN`. It has not been run yet.
