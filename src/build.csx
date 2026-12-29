#!/usr/bin/env dotnet-script
// Publishes the site to artifacts/site and the test apps to artifacts/apps. --site-only skips the test apps.
#nullable enable
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;

static string ScriptPath([CallerFilePath] string path = "") => path;
string src = Path.GetDirectoryName(Path.GetFullPath(ScriptPath()))!;
string output = Path.GetFullPath(Path.Combine(src, "../artifacts"));
bool siteOnly = Args.Contains("--site-only");

async Task Build(IEnumerable<string[]> jobs)
{
    using var slots = new SemaphoreSlim(4);
    var results = await Task.WhenAll(jobs.Select(async job =>
    {
        await slots.WaitAsync();
        try
        {
            var start = new ProcessStartInfo("dotnet", [.. job, "--nologo", "-v", "m"]) { WorkingDirectory = src, RedirectStandardOutput = true, RedirectStandardError = true };
            // These describe the runtime of this script, not the one the build should use.
            foreach (string name in new[] { "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH" }) start.Environment.Remove(name);
            using var process = Process.Start(start)!;
            var text = await Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            await process.WaitForExitAsync();
            Console.WriteLine($"[{process.ExitCode}] dotnet {string.Join(' ', job)}");
            if (process.ExitCode != 0) Console.WriteLine(string.Concat(text));
            return process.ExitCode;
        }
        finally { slots.Release(); }
    }));
    if (results.Any(code => code != 0)) throw new Exception("build failed");
}

// Each job has its own bin and obj, so one project can be published several ways at once.
string[] App(string project, string folder, string name, params string[] more) =>
    ["publish", $"TestApps/{project}", "-c", "Release", "-o", $"{output}/apps/{folder}/{name}", $"-p:ArtifactsPath={output}/jobs/{folder}-{name}", .. more];

if (!siteOnly)
{
    var jobs = new List<string[]>();
    foreach (string app in new[] { "Hello", "Keys", "AsyncMain", "AsyncInt", "Limits", "Watcher" })
        foreach (string framework in new[] { "net10.0", "net11.0" })
            jobs.Add(App(app, framework, app, "-f", framework));
    // The same async app compiled with runtime-async, which Mono may not support.
    jobs.Add(App("AsyncMain", "rtasync", "AsyncMain", "-f", "net11.0", "-p:Features=runtime-async=on"));
    jobs.Add(App("Stress", "net11.0", "Stress", "-f", "net11.0"));
    jobs.Add(App("ConsoloniaApp", "net8.0", "ConsoloniaAppTemplate"));

    // The same apps on a local Consolonia build, which has the mouse and 24-bit color.
    string consolonia = Path.GetFullPath(Path.Combine(src, "../../Consolonia/src"));
    bool hasConsolonia = Directory.Exists(consolonia);
    if (hasConsolonia)
    {
        jobs.Add(App("ConsoloniaApp", "ansi", "ConsoloniaAppTemplate"));
        jobs.Add(App("ConsoloniaText", "ansi", "ConsoloniaText"));
        jobs.Add(["build", $"{consolonia}/Consolonia/Consolonia.csproj", "-c", "Debug"]);
    }
    await Build(jobs);
    if (hasConsolonia)
    {
        foreach (string name in new[] { "ConsoloniaAppTemplate", "ConsoloniaText" })
            foreach (string dll in Directory.EnumerateFiles($"{consolonia}/Consolonia/bin/Debug/net8.0", "Consolonia*.dll"))
                File.Copy(dll, $"{output}/apps/ansi/{name}/{Path.GetFileName(dll)}", overwrite: true);
        await Build([["publish", $"{consolonia}/Consolonia.Gallery", "-c", "Debug", "-o", $"{output}/apps/ansi/Consolonia.Gallery"]]);
    }
}

// Incremental publish keeps a stale System.Console, so the site always starts clean.
string site = $"{output}/site", built = $"{output}/jobs/site-new";
foreach (string folder in new[] { $"{output}/jobs/site", built })
    if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
await Build([["publish", "DotNetTools.Net.Web", "-c", "Release", "-o", built, $"-p:ArtifactsPath={output}/jobs/site"]]);

// The old site stays until here, so that LocalWeb can run during a build and after a failed one.
Directory.CreateDirectory(site);
var files = Directory.EnumerateFiles(built, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(built, f)).ToHashSet();
foreach (string file in files)
{
    string target = Path.Combine(site, file);
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.Copy(Path.Combine(built, file), target, overwrite: true);
}
foreach (string old in Directory.GetFiles(site, "*", SearchOption.AllDirectories).Where(f => !files.Contains(Path.GetRelativePath(site, f)))) File.Delete(old);
