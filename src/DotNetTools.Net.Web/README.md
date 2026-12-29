# DotNetTools.Net.Web

The website: static files that load .NET in the browser, fetch a console app and run it. Publishing this project produces everything [dotnettools.net](https://dotnettools.net) serves.

| File | |
|---|---|
| `Program.cs` | Reads the page's address, loads the app and runs it on a thread of its own |
| `ToolPackage.cs` | Reads tool packages straight from nuget.org |
| `wwwroot/main.js` | The part that must be JavaScript: starts .NET and connects it to xterm.js |
| `wwwroot/touch.js` | Turns taps, swipes and long presses into mouse input, and opens the on-screen keyboard from the button in the title bar |
| `wwwroot/staticwebapp.config.json` | Headers and routing for Azure Static Web Apps |
| `wwwroot/xterm/` | xterm.js and its add-ons, with their licenses |

## How it works

1. The page starts the multithreaded .NET runtime once. It includes the whole class library, because an app may need any of it.
2. `/tools/<package>` is downloaded from nuget.org. `?app=/path/App.dll` loads a published app from the same site instead.
3. The app's assemblies load as they are. Nothing in them is changed.
4. Its `Main` runs, and the page shows the exit code or the error.

The project file also makes these substitutions:

- **`System.Console` and `FileSystemWatcher`** are replaced by our [ConsolePal](../DotNetTools.Net.ConsolePal) and [FileSystemWatcher](../DotNetTools.Net.FileSystemWatcher).
- **Windows console functions** (`kernel32`, `user32`) come from ConsolePal. Every app is told that it runs on Windows, in Windows Terminal: see `SayWindows` in `Program.cs`. `?os=browser` in the address turns that off, for testing.
- **SkiaSharp and HarfBuzzSharp** are linked in, and used instead of the copies apps bring.

## Hosting

Any static host will do if it can:

- send `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy: require-corp`, which .NET threads need, and
- answer `/tools/...` with `index.html`.

[LocalWeb](../DotNetTools.Net.LocalWeb) follows the same rules in code, so change both together.

## Building

Use `dotnet script ../build.csx -- --site-only`, which publishes to `artifacts/site`. It starts clean each time, because an incremental publish can keep an old `System.Console`.
