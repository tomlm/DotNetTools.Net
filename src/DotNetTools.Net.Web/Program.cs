using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;

return; // the page runs this only to set the command line, then calls Runner.Start

static partial class Runner
{
    /// <summary>
    /// Runs the app the page's address names: /tools/package[.nupkg][/version] from nuget.org, or ?app=/path/to/App.dll. The app gets its own thread, which may block freely.
    /// </summary>
    [JSExport]
    internal static Task<string> Start(string address)
    {
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => done.SetResult(LoadAndRun(new Uri(address)))) { Name = "app" }.Start();
        return done.Task;
    }

    /// <summary>The command line as a JSON array, for the page to give the runtime.</summary>
    [JSExport]
    internal static Task<string> CommandLine(string address) => Task.FromResult(JsonSerializer.Serialize(Arguments(new Uri(address))));

    /// <summary>?args= is a command line, where double quotes keep words together. Each ?arg= is one more argument, taken as it is.</summary>
    static string[] Arguments(Uri address)
    {
        var query = HttpUtility.ParseQueryString(address.Query);
        return [.. SplitCommandLine(query["args"] ?? ""), .. query.GetValues("arg") ?? []];
    }

    static List<string> SplitCommandLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, started = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && i + 1 < line.Length && line[i + 1] == '"') { current.Append(line[++i]); started = true; }
            else if (c == '"') { quoted = !quoted; started = true; }
            else if (!quoted && char.IsWhiteSpace(c))
            {
                if (started) result.Add(current.ToString());
                current.Clear();
                started = false;
            }
            else { current.Append(c); started = true; }
        }
        if (started) result.Add(current.ToString());
        return result;
    }

    static string LoadAndRun(Uri address)
    {
        try
        {
            var query = HttpUtility.ParseQueryString(address.Query);
            using var http = new HttpClient { BaseAddress = new Uri(address, "/") };
            var app = ToolAddress().Match(address.AbsolutePath) is { Success: true } tool
                ? ToolPackage.Load(http, tool.Groups["id"].Value, tool.Groups["version"] is { Success: true } v ? v.Value : null)
                : LoadPublished(http, query["app"] ?? throw new AppLoadException("Add /tools/<package> or ?app=<path to a published .dll> to the address."));
            return Run(app, Arguments(address), query["mode"] ?? "main").GetAwaiter().GetResult();
        }
        catch (AppLoadException e)
        {
            return e.Message;
        }
        catch (Exception e) when (MissingLibrary(e) is { } missing)
        {
            string? caller = missing.StackTrace?.Split('\n')[0].Trim();
            return $"This app needs the native library \"{missing.Message}\", which can't run in a browser. ({caller})";
        }
        catch (Exception e)
        {
            return "threw " + e;
        }
    }

    static DllNotFoundException? MissingLibrary(Exception? e) =>
        e is null ? null : e as DllNotFoundException ?? MissingLibrary(e.InnerException);

    static AppImage LoadPublished(HttpClient http, string path)
    {
        var deps = JsonNode.Parse(http.GetStringAsync(Path.ChangeExtension(path, ".deps.json")).GetAwaiter().GetResult())!;
        string folder = path[..(path.LastIndexOf('/') + 1)];
        // One at a time: each download under way can hold a thread, and the page has few (see pthreadPoolInitialSize in main.js).
        var assemblies = new Dictionary<string, byte[]>();
        foreach (var (name, file) in ToolPackage.RuntimeAssemblies(deps))
            if (name != Path.GetFileName(path)) assemblies[Path.GetFileNameWithoutExtension(name)] = http.GetByteArrayAsync(folder + file).GetAwaiter().GetResult();
        return new AppImage(http.GetByteArrayAsync(path).GetAwaiter().GetResult(), assemblies, []);
    }

    // mode "entry": invoke the compiler-generated entry point, as the real runtime does.
    // mode "main":  if that entry point only wraps a Task-returning Main, call and await Main.
    static async Task<string> Run(AppImage app, string[] args, string mode)
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            app.Assemblies.TryGetValue(name.Name!, out var image) ? context.LoadFromStream(new MemoryStream(image)) : null;
        foreach (var (path, data) in app.Files) WriteFile(path, data);
        // Windows ignores case and a missing .dll in library names. Win32.cs in DotNetTools.Net.ConsolePal supplies these two.
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) => Path.GetFileNameWithoutExtension(name).ToLowerInvariant() switch
        {
            "kernel32" when name != "kernel32.dll" => NativeLibrary.Load("kernel32.dll"),
            "user32" when name != "user32.dll" => NativeLibrary.Load("user32.dll"),
            _ => 0,
        };

        var assembly = AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(app.Main));
        var entry = assembly.EntryPoint ?? throw new AppLoadException("The app has no entry point.");
        var target = mode == "main" ? FindAsyncMain(entry) ?? entry : entry;
        object?[] argv = target.GetParameters().Length == 0 ? [] : [args];
        var result = target.Invoke(null, BindingFlags.DoNotWrapExceptions, null, argv, null);
        if (result is Task task)
        {
            await task;
            result = task is Task<int> t ? t.Result : null;
        }
        return $"exit {result ?? 0} via {target.Name}";
    }

    /// <summary>
    /// Tells every app that it is on Windows. Console libraries know two systems, Windows and Unix. On Unix they need native
    /// libraries such as libc and curses; what they need on Windows is in Win32.cs in DotNetTools.Net.ConsolePal.
    /// The page calls this before anything else, because the runtime keeps using a method that it has already compiled.
    /// </summary>
    [JSExport]
    internal static unsafe Task SayWindows()
    {
        typeof(Environment).GetField("s_osVersion", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, new OperatingSystem(PlatformID.Win32NT, new Version(10, 0, 19045)));
        Environment.SetEnvironmentVariable("WT_SESSION", Guid.NewGuid().ToString()); // Windows Terminal, so apps know they can use ANSI

        // OperatingSystem and RuntimeInformation have their answers compiled in, so this changes the core library in memory:
        // IsWindows gets the body of IsBrowser, which returns true, and IsOSPlatform's own name goes from BROWSER to WINDOWS.
        typeof(object).Assembly.TryGetRawMetadata(out byte* metadata, out int length);
        var reader = new MetadataReader(metadata, length);
        int* Body(string method) => (int*)(metadata + reader.GetTableMetadataOffset(TableIndex.MethodDef)
            + ((typeof(OperatingSystem).GetMethod(method, Type.EmptyTypes)!.MetadataToken & 0xFFFFFF) - 1) * reader.GetTableRowSize(TableIndex.MethodDef));
        byte[] name = [15, .. Encoding.Unicode.GetBytes("BROWSER"), 0]; // as the metadata stores it, with its length first
        int at = new ReadOnlySpan<byte>(metadata, length).IndexOf(name);
        if (at < 0) throw new InvalidOperationException("The core library has no platform name to change.");
        *Body(nameof(OperatingSystem.IsWindows)) = *Body(nameof(OperatingSystem.IsBrowser));
        Encoding.Unicode.GetBytes("WINDOWS").CopyTo(new Span<byte>(metadata + at + 1, 14));
        return Task.CompletedTask;
    }

    static void WriteFile(string path, byte[] data)
    {
        string root = Path.GetFullPath(AppContext.BaseDirectory), file = Path.GetFullPath(Path.Combine(root, path));
        if (!file.StartsWith(root, StringComparison.Ordinal)) throw new AppLoadException($"{path} is outside the app folder.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
    }

    // The generated wrapper's first call instruction is the call to the user's Main.
    static MethodInfo? FindAsyncMain(MethodInfo entry)
    {
        var il = entry.GetMethodBody()?.GetILAsByteArray();
        if (il is null) return null;
        int i = il.Length > 0 && il[0] == 0x02 ? 1 : 0; // ldarg.0
        if (il.Length < i + 5 || il[i] != 0x28) return null; // call
        return entry.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1)) is MethodInfo m
            && m.DeclaringType == entry.DeclaringType
            && typeof(Task).IsAssignableFrom(m.ReturnType) ? m : null;
    }

    [GeneratedRegex(@"^/tools?/(?<id>[\w.-]+?)(?:\.nupkg)?(?:/(?<version>[\w.+-]+))?/?$")]
    private static partial Regex ToolAddress();
}
