using Consolonia.Core.Drawing.PixelBufferImplementation.EgaConsoleColor;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;
using Consolonia;
using Consolonia.Core.Drawing.PixelBufferImplementation;
using Consolonia.Core.Infrastructure;
using Consolonia.PlatformSupport;

namespace ConsoloniaAppTemplate
{
    // Runs the sample app on the console named by the first argument and logs every input event.
    public static class Program
    {
        private static void Main(string[] args)
        {
            if (args[0] == "gallery")
            {
                // What UseAutoDetectedConsole does on a platform it does not know.
                bool ansi = AnsiConsole.IsSupported();
                Consolonia.Gallery.Program.BuildAvaloniaApp()
                    .UseConsole(ansi ? new AnsiConsole() : new DefaultNetConsole())
                    .UseAutoDetectClipboard()
                    .UseConsoleColorMode(ansi ? new RgbConsoleColorMode() : new EgaConsoleColorMode(true))
                    .StartWithConsoleLifetime(args[1..]);
                Console.WriteLine($"The probe chose {(ansi ? nameof(AnsiConsole) : nameof(DefaultNetConsole))}.");
                return;
            }

            var log = new StreamWriter(args[1]) { AutoFlush = true };
            void Log(string line) { lock (log) log.WriteLine(line); }
            ConsoleBase console = args[0] == "ansi" ? new AnsiConsole() : new CursesConsole();
            console.KeyEvent += (key, c, modifiers, down, _, _) => Log($"key {(down ? "down" : "up")} {modifiers} {key} {(int)c}");
            console.MouseEvent += (type, point, wheel, modifiers) => Log($"mouse {type} {point.X:0.##},{point.Y:0.##} {wheel} {modifiers}");
            console.TextInputEvent += (text, _, _) => Log("text " + text.Replace("\r", "\\r"));
            console.FocusEvent += focused => Log("focus " + focused);
            console.Resized += () => Log($"size {console.Size.Width}x{console.Size.Height}");
            Log($"caps {console.Capabilities} shapes {console.SupportedPointerShapes.Count}");
            if (args.Contains("child"))
                new Timer(_ => { using var p = Process.Start("sh", "-c true"); p.WaitForExit(); Log("child done"); }, null, 3000, -1);
            if (args.Contains("idle"))
                new Timer(_ => { var a = Process.GetCurrentProcess().TotalProcessorTime; Thread.Sleep(8000); Log($"cpu {(Process.GetCurrentProcess().TotalProcessorTime - a).TotalMilliseconds / 80:0.00}%"); }, null, 4000, -1);
            BuildAvaloniaApp().UseConsole(console).UseAutoDetectClipboard().UseConsoleColorMode(new RgbConsoleColorMode()).StartWithConsoleLifetime([]);
            Log("exited");
        }

        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseConsolonia().LogToException();
    }
}
