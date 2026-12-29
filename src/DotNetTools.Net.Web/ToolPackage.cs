using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

/// <summary>An app ready to run: its main assembly, the assemblies it needs, and its other files.</summary>
sealed record AppImage(byte[] Main, Dictionary<string, byte[]> Assemblies, Dictionary<string, byte[]> Files);

/// <summary>Loads a .NET tool package straight from nuget.org, which allows requests from any web page.</summary>
static partial class ToolPackage
{
    const string Feed = "https://api.nuget.org/v3-flatcontainer";
    const long MaxWholeDownload = 32 * 1024 * 1024;

    public static AppImage Load(HttpClient http, string id, string? version)
    {
        id = id.ToLowerInvariant();
        version ??= LatestVersion(http, id);
        Status($"Downloading {id} {version}...");

        using var zip = new ZipArchive(Open(http, $"{Feed}/{id}/{version}/{id}.{version}.nupkg"));
        var entries = zip.Entries.Where(e => e.Name != "").DistinctBy(e => Uri.UnescapeDataString(e.FullName))
            .ToDictionary(e => Uri.UnescapeDataString(e.FullName));

        var builds = entries.Keys.Select(k => SettingsPath().Match(k)).Where(m => m.Success).ToList();
        if (builds.Count == 0) throw new AppLoadException($"{id} {version} is not a .NET tool.");
        var build = builds.Where(m => m.Groups["rid"].Value == "any" && Framework(m) <= Environment.Version.Major).MaxBy(Framework)
            ?? throw new AppLoadException($"{id} {version} has no build that runs here, only: {string.Join(", ", builds.Select(m => $"{m.Groups["tfm"]}/{m.Groups["rid"]}"))}.");

        XDocument settings;
        using (var stream = entries[build.Value].Open()) settings = XDocument.Load(stream);
        string? main = (string?)settings.Descendants("Command").FirstOrDefault()?.Attribute("EntryPoint");
        if (main is null)
        {
            // The package only points to one package per platform.
            var any = settings.Descendants("RuntimeIdentifierPackage").FirstOrDefault(p => (string?)p.Attribute("RuntimeIdentifier") == "any")
                ?? throw new AppLoadException($"{id} {version} only has native builds, which cannot run in a browser.");
            return Load(http, (string)any.Attribute("Id")!, version);
        }
        if (!main.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new AppLoadException($"{id} {version} is a native program, which cannot run in a browser.");

        string folder = build.Value[..(build.Value.LastIndexOf('/') + 1)], stem = folder + main[..^4];
        byte[] Read(string path)
        {
            using var stream = entries[path].Open();
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        if (entries.ContainsKey(stem + ".runtimeconfig.json"))
        {
            var options = JsonNode.Parse(new MemoryStream(Read(stem + ".runtimeconfig.json")))?["runtimeOptions"];
            var missing = new[] { options?["framework"] }.Concat(options?["frameworks"]?.AsArray() ?? [])
                .Select(f => (string?)f?["name"]).Where(n => n is not null and not "Microsoft.NETCore.App").ToList();
            if (missing.Count > 0) throw new AppLoadException($"{id} {version} needs {string.Join(", ", missing)}, which is not available here.");
        }

        var paths = entries.ContainsKey(stem + ".deps.json")
            ? RuntimeAssemblies(JsonNode.Parse(new MemoryStream(Read(stem + ".deps.json")))!)
            : entries.Keys.Where(k => k.StartsWith(folder) && k.EndsWith(".dll") && !k[folder.Length..].Contains('/')).ToDictionary(k => Path.GetFileName(k), k => k[folder.Length..]);
        var wanted = paths.Where(p => p.Key != main && entries.ContainsKey(folder + p.Value)).ToList();
        var assemblies = new Dictionary<string, byte[]>();
        foreach (var (name, path) in wanted)
        {
            Status($"Loading {id} {version}: {assemblies.Count + 1} of {wanted.Count} libraries");
            assemblies[Path.GetFileNameWithoutExtension(name)] = Read(folder + path);
        }

        // Whatever else the tool brought along, such as settings and themes, but nothing native or for debugging.
        var files = entries.Keys.Where(k => k.StartsWith(folder) && !k.StartsWith(folder + "runtimes/") && k != build.Value && !NotData().IsMatch(k))
            .ToDictionary(k => k[folder.Length..], Read);
        Status("");
        return new AppImage(Read(folder + main), assemblies, files);
    }

    /// <summary>File name to path, for the assemblies a deps.json says to load in a browser.</summary>
    public static Dictionary<string, string> RuntimeAssemblies(JsonNode deps)
    {
        var result = new Dictionary<string, string>();
        foreach (var (_, library) in deps["targets"]![(string)deps["runtimeTarget"]!["name"]!]!.AsObject())
        {
            foreach (var (path, _) in library!["runtime"]?.AsObject() ?? []) result[Path.GetFileName(path)] = Path.GetFileName(path);
            foreach (var (path, target) in library["runtimeTargets"]?.AsObject() ?? [])
                if ((string?)target!["rid"] == "browser" && (string?)target["assetType"] == "runtime") result[Path.GetFileName(path)] = path;
        }
        return result.Where(p => p.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToDictionary();
    }

    static string LatestVersion(HttpClient http, string id)
    {
        try
        {
            var versions = http.GetFromJsonAsync<JsonNode>($"{Feed}/{id}/index.json").GetAwaiter().GetResult()!["versions"]!.AsArray().Select(v => (string)v!).ToList();
            return versions.LastOrDefault(v => !v.Contains('-')) ?? versions[^1];
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new AppLoadException($"nuget.org has no package named \"{id}\".");
        }
    }

    static Stream Open(HttpClient http, string url)
    {
        using var head = http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url)).GetAwaiter().GetResult();
        if (head.StatusCode == HttpStatusCode.NotFound) throw new AppLoadException($"nuget.org has no {Path.GetFileName(url)}.");
        long size = head.EnsureSuccessStatusCode().Content.Headers.ContentLength ?? 0;
        return size is > 0 and <= MaxWholeDownload
            ? new MemoryStream(http.GetByteArrayAsync(url).GetAwaiter().GetResult())
            : new RangeStream(http, url, size);
    }

    static int Framework(Match build) => build.Groups["tfm"].Value switch
    {
        "any" => 0,
        var tfm when NetVersion().Match(tfm) is { Success: true } m => int.Parse(m.Groups[1].Value),
        _ => int.MaxValue,
    };

    static void Status(string text) => Console.Write($"\r\e[K{text}");

    [GeneratedRegex(@"^tools/(?<tfm>[^/]+)/(?<rid>[^/]+)/DotnetToolSettings\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex SettingsPath();
    [GeneratedRegex(@"^net(?:coreapp)?(\d+)\.\d+$")]
    private static partial Regex NetVersion();
    [GeneratedRegex(@"\.(dll|exe|so|dylib|a|pdb)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotData();
}

/// <summary>A problem with the app itself, shown without a stack trace.</summary>
sealed class AppLoadException(string message) : Exception(message);

/// <summary>Reads a remote file piece by piece, so a large package need not be downloaded whole.</summary>
sealed class RangeStream(HttpClient http, string url, long length) : Stream
{
    const int BlockSize = 1024 * 1024;
    readonly Dictionary<long, byte[]> _blocks = [];

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get; set; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (Position >= length) return 0;
        long index = Position / BlockSize;
        if (!_blocks.TryGetValue(index, out var block))
        {
            if (_blocks.Count == 8) _blocks.Clear();
            _blocks[index] = block = Download(index * BlockSize, Math.Min(length, (index + 1) * BlockSize) - 1);
        }
        var available = block.AsSpan((int)(Position % BlockSize));
        int n = Math.Min(available.Length, buffer.Length);
        available[..n].CopyTo(buffer);
        Position += n;
        return n;
    }

    byte[] Download(long from, long to)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(from, to) } };
        // Chrome's cache can answer a range request with the wrong status.
        request.Options.Set(new HttpRequestOptionsKey<IDictionary<string, object>>("WebAssemblyFetchOptions"), new Dictionary<string, object> { ["cache"] = "no-store" });
        using var response = http.SendAsync(request).GetAwaiter().GetResult();
        if (response.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException($"Asked for bytes {from}-{to} of {url}, got {(int)response.StatusCode}.");
        return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
    }

    public override long Seek(long offset, SeekOrigin origin) =>
        Position = offset + origin switch { SeekOrigin.Current => Position, SeekOrigin.End => length, _ => 0 };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
