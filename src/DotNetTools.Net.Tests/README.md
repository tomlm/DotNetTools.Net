# DotNetTools.Net.Tests

Runs real console apps on the site in Chromium, with NUnit and Playwright, and checks what appears in the terminal.

```powershell
cd src
./build.ps1                                 # the site and the test apps
dotnet test DotNetTools.Net.Tests
```

The first run downloads Chromium. The tests need internet access, because some run tools from nuget.org. They start their own server on port 8123, so [LocalWeb](../DotNetTools.Net.LocalWeb) can keep running.

## What runs

- **Test apps** from `../TestApps`: ordinary console apps with no reference to this project, which is the point.
- **Tools from nuget.org**, as a visitor would run them.
- **Known failures**, named that way, which check that something unsupported still fails as expected. If one starts working, its test fails and can be updated.

Some tests need a build of [Consolonia](https://github.com/Consolonia/Consolonia) from a `Consolonia` folder next to this repository. Without it they are skipped.

## Slow tests

These only run when asked for, one category at a time:

```powershell
dotnet test DotNetTools.Net.Tests --filter TestCategory=pages
```

| Category | |
|---|---|
| `pages` | Opens every page of the Consolonia gallery, in three tabs |
| `soak` | Keeps apps busy for a while |
| `starts` | Starts apps over and over, looking for the rare failed start |
| `stress` | Provokes the known .NET threading crash, so it usually fails |
