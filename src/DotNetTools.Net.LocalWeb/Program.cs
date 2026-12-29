using DotNetTools.Net.LocalWeb;

string port = args.FirstOrDefault() ?? "8080";
await using var app = await LocalSite.StartAsync(port);
foreach (string path in new[] { 
    "tools/consolonia.gallery", 
    "tools/editdotnet", 
    "tools/notepad.tui", 
    "tools/dotnetsay?args=this%20is%20a%20test", 
    "tools/dotnet-outdated-tool?args=--help",
    "?app=/apps/ansi/Consolonia.Gallery/Consolonia.Gallery.dll", 
    "?app=/apps/ansi/ConsoloniaAppTemplate/ConsoloniaAppTemplate.dll", 
    "?app=/apps/ansi/ConsoloniaText/ConsoloniaText.dll",
    "?app=/apps/net11.0/Keys/Keys.dll", 
    "?app=/apps/net11.0/Hello/Hello.dll" 
    })
    Console.WriteLine($"http://127.0.0.1:{port}/{path}");
// A local build of Edit.NET, which build.csx does not make.
if (File.Exists(Path.Combine(LocalSite.Artifacts, "apps/editnet/Edit.NET.dll")))
    Console.WriteLine($"http://127.0.0.1:{port}/?app=/apps/editnet/Edit.NET.dll");
Console.WriteLine("Ctrl+C to stop");
await app.WaitForShutdownAsync();
