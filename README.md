# DotNetTools.Net

Run .NET tools and console apps in a browser tab, unmodified: **[dotnettools.net](https://dotnettools.net)**

Name a tool from nuget.org in the address, and the page downloads the package and runs it in a terminal:

- [dotnettools.net/tools/dotnetsay?args=hello](https://dotnettools.net/tools/dotnetsay?args=hello)
- [dotnettools.net/tools/consolonia.gallery](https://dotnettools.net/tools/consolonia.gallery)

There is no server behind it. The site is static files, and the tool runs on .NET compiled to WebAssembly, inside the tab.

## Addresses

| Address | Runs |
|---|---|
| `/tools/foo` | The latest version of `foo` |
| `/tools/foo/1.2.3` | That version |
| `/tools/foo?args=one "two words"` | `foo one "two words"` |
| `/tools/foo?arg=one&arg=two` | The same idea, with each argument taken exactly as written |

In `args`, write `&` as `%26`, `#` as `%23` and `+` as `%2B`.

## What works

Tools written purely in .NET have a good chance: arguments, exit codes, colors, `ReadKey`, `ReadLine`, threads, `async Main`, HTTP to sites that allow it, and full-screen apps such as those built with [Consolonia](https://github.com/Consolonia/Consolonia) or Terminal.Gui 1.

What doesn't:

- **Native libraries**, apart from SkiaSharp and HarfBuzzSharp, and the Windows console functions, which the site supplies.
- **Starting other programs**, such as `git` or `dotnet`.
- **Your files.** A tool sees an empty in-memory file system that is gone when the tab closes.
- **Tools that need the .NET SDK** or the ASP.NET Core or Windows Desktop runtimes.

.NET's WebAssembly threads are still experimental. Now and then an app fails to start, and refreshing the page helps. Apps with several busy threads can crash ([dotnet/runtime#137903](https://github.com/dotnet/runtime/issues/137903)).

## Security

A link can make the page run any package on nuget.org. Its code stays inside the browser tab, but it can do whatever a script on the page could. So the site has a domain of its own, with no accounts, cookies or secrets, and anyone hosting a copy should do the same.

## Running it locally

You need the .NET 11 SDK, PowerShell 7, and the WebAssembly tools: `dotnet workload install wasm-tools`.

```powershell
cd src
dotnet script build.csx -- --site-only
dotnet run --project DotNetTools.Net.LocalWeb
```

Then open one of the addresses it prints. The build takes a minute or two, mostly to link Skia.

## What's here

| Folder | |
|---|---|
| [DotNetTools.Net.Web](src/DotNetTools.Net.Web) | The website |
| [DotNetTools.Net.ConsolePal](src/DotNetTools.Net.ConsolePal) | `System.Console` for the browser |
| [DotNetTools.Net.FileSystemWatcher](src/DotNetTools.Net.FileSystemWatcher) | `FileSystemWatcher` for the browser |
| [DotNetTools.Net.LocalWeb](src/DotNetTools.Net.LocalWeb) | Runs the site on your machine |
| [DotNetTools.Net.Tests](src/DotNetTools.Net.Tests) | Browser tests |
| [docs/findings.md](docs/findings.md) | What we tried, what failed, and why |

To publish, run the **Deploy site** workflow from the Actions tab. Pushing doesn't deploy.

## License

[MIT](LICENSE). It builds on source from [dotnet/runtime](https://github.com/dotnet/runtime) and includes [xterm.js](https://github.com/xtermjs/xterm.js), both also MIT.
