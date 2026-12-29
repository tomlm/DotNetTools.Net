using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace System;

// The platform layer: xterm.js behind a blocking input ring and a write call.
internal static partial class ConsolePal
{
    static readonly TerminalFormatStrings s_strings = new(null);
    static readonly Decoder s_decoder = Encoding.UTF8.GetDecoder();
    static readonly List<char> s_input = [];
    static Encoding s_inputEncoding = new UTF8Encoding(false), s_outputEncoding = new UTF8Encoding(false);
    static ConsoleColor s_fore = (ConsoleColor)(-1), s_back = (ConsoleColor)(-1);
    static bool s_cursorVisible = true;
    static string s_title = "";

    // Normally from terminfo. Without it the parser takes xterm's Shift+Tab for a function key.
    static ConsolePal() => s_strings.KeyFormatToConsoleKey["\e[Z"] = new ConsoleKeyInfo('\t', ConsoleKey.Tab, shift: true, alt: false, control: false);

    internal static void EnsureConsoleInitialized() { }

    // --- input

    // Input state is guarded by s_input. Never write output while holding it: in the threaded
    // build output goes through the UI thread, which may itself be delivering input.
    static int s_cursorRequests;
    static (int Left, int Top)? s_cursorReport;

    /// <summary>Handles bytes from the terminal. Call with s_input locked.</summary>
    static void Receive(byte[] bytes)
    {
        char[] chars = new char[s_decoder.GetCharCount(bytes, 0, bytes.Length)];
        s_decoder.GetChars(bytes, 0, bytes.Length, chars, 0);
        string text = new(chars);
        if (s_cursorRequests > 0 && CursorReport.Match(text) is { Success: true } m)
        {
            s_cursorReport = (int.Parse(m.Groups[2].ValueSpan) - 1, int.Parse(m.Groups[1].ValueSpan) - 1);
            text = text.Remove(m.Index, m.Length);
        }
        foreach (char c in text)
        {
            if (c == '\x03' && !TreatControlCAsInput) Interrupt();
            else s_input.Add(c);
        }
    }

    static void Interrupt()
    {
        static void Raise() { if (!PosixSignalRegistration.Raise(PosixSignal.SIGINT)) Environment.Exit(130); }
        new Thread(Raise) { IsBackground = true }.Start();
    }

    /// <summary>Waits up to timeoutMs (-1: forever) for input. Call with s_input locked.</summary>
    static bool Fill(int timeoutMs)
    {
        return Monitor.Wait(s_input, timeoutMs);
    }

    public static bool KeyAvailable
    {
        get { lock (s_input) { if (s_input.Count == 0) Fill(0); return s_input.Count > 0; } }
    }

    /// <summary>Waits for input, and takes it if it starts with the pattern. The prefix tells when more is still to come.</summary>
    internal static Match? TakeInput(Regex pattern, string prefix)
    {
        lock (s_input)
        {
            while (s_input.Count == 0) Fill(-1);
            while (true)
            {
                string text = new([.. s_input]);
                if (pattern.Match(text) is { Success: true } match) { s_input.RemoveRange(0, match.Length); return match; }
                if (!text.StartsWith(prefix, StringComparison.Ordinal) || !Fill(20)) return null;
            }
        }
    }

    /// <summary>Waits up to timeoutMs for input, or for anything else that wakes the readers.</summary>
    internal static bool WaitForInput(int timeoutMs)
    {
        lock (s_input) { if (s_input.Count == 0) Fill(timeoutMs); return s_input.Count > 0; }
    }

    internal static void WakeReaders() { lock (s_input) Monitor.PulseAll(s_input); }

    /// <summary>Everything that has arrived, undecoded.</summary>
    internal static string TakeAll()
    {
        lock (s_input) { string text = new([.. s_input]); s_input.Clear(); return text; }
    }

    public static ConsoleKeyInfo ReadKey(bool intercept)
    {
        ConsoleKeyInfo key;
        lock (s_input)
        {
            while (s_input.Count == 0) Fill(-1);
            if (s_input is ['\e']) Fill(20); // a lone ESC, or a sequence still arriving?
            char[] buffer = [.. s_input];
            int start = 0;
            key = KeyParser.Parse(buffer, s_strings, 0, 0x7f, ref start, buffer.Length);
            s_input.RemoveRange(0, start);
        }
        if (!intercept && key.KeyChar >= ' ') Console.Write(key.KeyChar);
        return key;
    }

    public static bool TreatControlCAsInput { get; set; }

    internal static TextReader GetOrCreateReader() =>
        SyncTextReader.GetSynchronizedTextReader(new StreamReader(OpenStandardInput(), s_inputEncoding, false));

    public static Stream OpenStandardInput() => new TerminalStream(FileAccess.Read);

    /// <summary>One edited, echoed line including its newline, like a terminal in cooked mode.</summary>
    static string ReadCookedLine()
    {
        var line = new StringBuilder();
        while (true)
        {
            ConsoleKeyInfo key = ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.Out.Write("\n"); return line.Append('\n').ToString(); }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (line.Length > 0) { line.Length--; Console.Out.Write("\b \b"); }
            }
            else if (key.KeyChar >= ' ') { line.Append(key.KeyChar); Console.Out.Write(key.KeyChar); }
        }
    }

    sealed class TerminalStream(FileAccess access) : ConsoleStream(access)
    {
        byte[] _pending = [];
        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            if (_pending.Length == 0) _pending = s_inputEncoding.GetBytes(ReadCookedLine());
            int n = Math.Min(buffer.Length, _pending.Length);
            _pending.AsSpan(0, n).CopyTo(buffer);
            _pending = _pending[n..];
            return n;
        }
        public override void Write(ReadOnlySpan<byte> buffer) => Js.Write(buffer.ToArray());
    }

    // --- output

    public static Stream OpenStandardOutput() => new TerminalStream(FileAccess.Write);
    public static Stream OpenStandardError() => new TerminalStream(FileAccess.Write);

    internal static void WriteRaw(byte[] data) => Js.Write(data);

    static void Ansi(string sequence)
    {
        Console.Out.Flush();
        Js.Write(Encoding.ASCII.GetBytes(sequence));
    }

    // ConsoleColor orders its bits blue-green-red; ANSI orders them red-green-blue.
    internal static int AnsiColor(ConsoleColor c) => ((int)c & 8) * 60 / 8 + (((int)c & 1) << 2 | (int)c & 2 | ((int)c & 4) >> 2);

    public static ConsoleColor ForegroundColor { get => s_fore; set { s_fore = value; Ansi((int)value < 0 ? "\e[39m" : $"\e[{30 + AnsiColor(value)}m"); } }
    public static ConsoleColor BackgroundColor { get => s_back; set { s_back = value; Ansi((int)value < 0 ? "\e[49m" : $"\e[{40 + AnsiColor(value)}m"); } }
    public static void ResetColor() { s_fore = s_back = (ConsoleColor)(-1); Ansi("\e[0m"); }
    public static void Clear() => Ansi("\e[H\e[2J\e[3J");
    public static void Beep() => Ansi("\a");
    public static void SetCursorPosition(int left, int top) => Ansi($"\e[{top + 1};{left + 1}H");
    public static bool CursorVisible { get => s_cursorVisible; set { s_cursorVisible = value; Ansi(value ? "\e[?25h" : "\e[?25l"); } }
    public static string Title { get => s_title; set { s_title = value; Js.Write(Encoding.UTF8.GetBytes($"\e]0;{value}\a")); } }

    [GeneratedRegex(@"\e\[(\d+);(\d+)R")]
    private static partial Regex CursorReport { get; }

    public static (int Left, int Top) GetCursorPosition()
    {
        lock (s_input) { s_cursorRequests++; s_cursorReport = null; }
        Ansi(TerminalFormatStrings.CursorPositionReport);
        lock (s_input)
        {
            while (s_cursorReport is null && Fill(2000)) { }
            s_cursorRequests--;
            return s_cursorReport ?? (0, 0);
        }
    }

    public static int WindowWidth { get => Js.Cols(); set => throw new PlatformNotSupportedException(); }
    public static int WindowHeight { get => Js.Rows(); set => throw new PlatformNotSupportedException(); }
    public static int BufferWidth { get => Js.Cols(); set => throw new PlatformNotSupportedException(); }
    public static int BufferHeight { get => Js.Rows(); set => throw new PlatformNotSupportedException(); }
    public static int LargestWindowWidth => Js.Cols();
    public static int LargestWindowHeight => Js.Rows();
    public static int WindowLeft { get => 0; set => throw new PlatformNotSupportedException(); }
    public static int WindowTop { get => 0; set => throw new PlatformNotSupportedException(); }

    public static Encoding InputEncoding => s_inputEncoding;
    public static void SetConsoleInputEncoding(Encoding enc) => s_inputEncoding = enc;
    public static Encoding OutputEncoding => s_outputEncoding;
    public static void SetConsoleOutputEncoding(Encoding enc) => s_outputEncoding = enc;
    public static bool IsInputRedirectedCore() => false;
    public static bool IsOutputRedirectedCore() => false;
    public static bool IsErrorRedirectedCore() => false;

    // --- not available on Unix terminals either, or no handle to give out
    public static SafeFileHandle OpenStandardInputHandle() => throw new PlatformNotSupportedException();
    public static SafeFileHandle OpenStandardOutputHandle() => throw new PlatformNotSupportedException();
    public static SafeFileHandle OpenStandardErrorHandle() => throw new PlatformNotSupportedException();
    public static bool NumberLock => throw new PlatformNotSupportedException();
    public static bool CapsLock => throw new PlatformNotSupportedException();
    public static int CursorSize { get => 100; set => throw new PlatformNotSupportedException(); }
    public static void Beep(int frequency, int duration) => throw new PlatformNotSupportedException();
    public static void MoveBufferArea(int sl, int st, int sw, int sh, int tl, int tt, char c, ConsoleColor f, ConsoleColor b) => throw new PlatformNotSupportedException();
    public static void SetBufferSize(int width, int height) => throw new PlatformNotSupportedException();
    public static void SetWindowPosition(int left, int top) => throw new PlatformNotSupportedException();
    public static void SetWindowSize(int width, int height) => throw new PlatformNotSupportedException();

    static partial class Js
    {
        internal static volatile int s_cols = 80, s_rows = 24;
        internal static int Cols() => s_cols;
        internal static int Rows() => s_rows;
        [JSImport("write", "page")] internal static partial void Write(byte[] data);
    }

    // Called by the page, which may only make asynchronous calls into the threaded runtime.
    internal static partial class TerminalInput
    {
        [JSExport]
        internal static Task OnInput(byte[] bytes)
        {
            lock (s_input) { Receive(bytes); Monitor.PulseAll(s_input); }
            return Task.CompletedTask;
        }

        [JSExport]
        internal static Task OnResize(int cols, int rows) { Js.s_cols = cols; Js.s_rows = rows; return Task.CompletedTask; }
    }
}
