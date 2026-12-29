# DotNetTools.Net.ConsolePal

`System.Console` for the browser, on xterm.js. In a browser .NET's own version can do little more than write text. This one also has `ReadKey`, `ReadLine`, colors, cursor position, window size, title and Ctrl+C.

It builds a file named `System.Console.dll` with the same identity as Microsoft's, so apps use it without knowing.

## What's Microsoft's and what's ours

| | |
|---|---|
| `sources.txt` | The files taken unedited from [dotnet/runtime](https://github.com/dotnet/runtime): the public API and the key parser |
| `ConsolePal.Xterm.cs` | Ours: the platform layer that .NET writes separately for each operating system |
| `Win32.cs` | Ours: the Windows console functions in `kernel32` and `user32` that some apps, such as those on Terminal.Gui 1, call directly |
| `Shims.cs` | Ours: error messages, and a stand-in for the Ctrl+C signal |

The build downloads Microsoft's files once, into `artifacts/upstream`. `../RuntimeLibrary.targets` does that and is shared with [FileSystemWatcher](../DotNetTools.Net.FileSystemWatcher).

`../ecma.pub` is Microsoft's **public** key, which gives the DLL the right identity. It isn't a secret.

## How it works

- **Output** goes to the page as bytes, with ANSI codes for colors and cursor movement.
- **Input** arrives from the page and wakes whichever thread is waiting for it. Apps run on their own thread, so `ReadKey` can block without freezing the page.

## Limits

- Setting the window or buffer size, `MoveBufferArea`, and `CapsLock` or `NumberLock` throw `PlatformNotSupportedException`.
- Input through `Console.OpenStandardInput()` arrives a line at a time.

## Moving to a new .NET version

`UpstreamTag` in `../RuntimeLibrary.targets` must match the browser runtime the site is built with. Change it together with the SDK version in `.github/workflows/deploy.yml`. If Microsoft's code moved, the build fails rather than the site.
