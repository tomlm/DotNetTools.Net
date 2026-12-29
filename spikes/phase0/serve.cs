#:sdk Microsoft.NET.Sdk.Web
#:property PublishAot=false
// Local server: dotnet run serve.cs [port]
using System.Runtime.CompilerServices;
using Microsoft.Extensions.FileProviders;

string here = Path.GetDirectoryName(SourcePath())!;
string port = args.FirstOrDefault() ?? "8080";

var builder = WebApplication.CreateBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
var app = builder.Build();

app.Use((context, next) =>
{
    // SharedArrayBuffer, and so .NET threads, need both of these.
    context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
    context.Response.Headers["Cross-Origin-Embedder-Policy"] = "require-corp";
    context.Response.Headers.CacheControl = "no-store";
    // /tools/<package> is the same page, which then loads the package from nuget.org.
    if (context.Request.Path == "/" || context.Request.Path.StartsWithSegments("/tools") || context.Request.Path.StartsWithSegments("/tool"))
        context.Request.Path = "/index.html";
    return next();
});
Mount("", "out/host/wwwroot");
Mount("/apps", "out/apps");

await app.StartAsync();
foreach (string path in new[] { "tools/consolonia.gallery", "?app=/apps/ansi/Consolonia.Gallery/Consolonia.Gallery.dll", "?app=/apps/ansi/ConsoloniaAppTemplate/ConsoloniaAppTemplate.dll", "?app=/apps/ansi/ConsoloniaText/ConsoloniaText.dll",
    "?app=/apps/net11.0/Keys/Keys.dll", "?app=/apps/net11.0/Hello/Hello.dll", "tools/dotnetsay?args=this%20is%20a%20test", "tools/dotnet-outdated-tool?args=--help" })
    Console.WriteLine($"http://127.0.0.1:{port}/{path}");
Console.WriteLine("Ctrl+C to stop");
await app.WaitForShutdownAsync();

void Mount(string url, string folder) => app.UseStaticFiles(new StaticFileOptions
{
    RequestPath = url,
    FileProvider = new PhysicalFileProvider(Path.Combine(here, folder)),
    ServeUnknownFileTypes = true, // .dll, .dat
});

static string SourcePath([CallerFilePath] string path = "") => path;
