# DotNetTools.Net.FileSystemWatcher

`FileSystemWatcher` for the browser. .NET's own version throws `PlatformNotSupportedException` as soon as an app creates one, which stops tools that only wanted to notice changed files.

It builds a file named `System.IO.FileSystem.Watcher.dll` with the same identity as Microsoft's, so apps use it without knowing.

## How it works

The browser's in-memory file system doesn't report changes, so this compares snapshots of the folder every half second and raises `Created`, `Changed`, `Deleted` and `Renamed` for the differences.

| | |
|---|---|
| `sources.txt` | The files taken unedited from [dotnet/runtime](https://github.com/dotnet/runtime): the public API |
| `FileSystemWatcher.Polling.cs` | Ours: the platform layer |
| `Shims.cs` | Ours: error messages |

It is built the same way as [ConsolePal](../DotNetTools.Net.ConsolePal), which explains the shared build steps.

## Differences from other platforms

- Events can come up to half a second late, or a little more in a large folder.
- Several changes to a file between two snapshots give one event. A file created and deleted in between gives none.
- A rename is a guess: one file went, and one with the same size and time appeared.
- Changes to a folder itself, such as its time, aren't reported.
