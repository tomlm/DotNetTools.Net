using System.Runtime.CompilerServices;
using Microsoft.Extensions.FileProviders;

namespace DotNetTools.Net.LocalWeb;

/// <summary>Serves artifacts/site, with artifacts/apps under /apps. src/build.csx fills both.</summary>
public static class LocalSite
{
    public static string Artifacts { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../artifacts"));

    public static async Task<WebApplication> StartAsync(string port)
    {
        string site = Path.Combine(Artifacts, "site", "wwwroot"), apps = Path.Combine(Artifacts, "apps");
        if (!Directory.Exists(site)) throw new DirectoryNotFoundException($"{site} does not exist. Run: dotnet script src/build.csx.");
        Directory.CreateDirectory(apps);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        app.Use((context, next) =>
        {
            // The same headers and addresses as staticwebapp.config.json. SharedArrayBuffer, and so .NET threads, need the first two.
            context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
            context.Response.Headers["Cross-Origin-Embedder-Policy"] = "require-corp";
            context.Response.Headers.CacheControl = "no-store";
            // /tools/<package> is the same page, which then loads the package from nuget.org.
            if (context.Request.Path == "/" || context.Request.Path.StartsWithSegments("/tools") || context.Request.Path.StartsWithSegments("/tool"))
                context.Request.Path = "/index.html";
            return next();
        });
        Mount("", site);
        Mount("/apps", apps);
        await app.StartAsync();
        return app;

        void Mount(string url, string folder) => app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = url,
            FileProvider = new PhysicalFileProvider(folder),
            ServeUnknownFileTypes = true, // .dll, .dat
        });
    }

    private static string SourcePath([CallerFilePath] string path = "") => path;
}
