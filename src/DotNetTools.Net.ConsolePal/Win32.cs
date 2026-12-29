using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace System;

/// <summary>
/// The parts of the Windows console that apps call directly, on xterm.js. The declarations put a function in the
/// runtime's table of native functions; the exported methods are what runs. Small structs are passed by address.
/// </summary>
internal static unsafe partial class Win32
{
    const string Kernel = "kernel32.dll", User = "user32.dll";
    const int ScreenHandle = 4;
    const uint ProcessedInput = 1, MouseInput = 0x10;

    struct Coord { public short X, Y; }
    struct SmallRect { public short Left, Top, Right, Bottom; }
    struct CharInfo { public char Char; public ushort Attributes; }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    struct InputRecord
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort VirtualKey;
        [FieldOffset(14)] public char Char;
        [FieldOffset(16)] public uint KeyModifiers;
        [FieldOffset(4)] public Coord Mouse;
        [FieldOffset(8)] public int Buttons;
        [FieldOffset(12)] public uint MouseModifiers;
        [FieldOffset(16)] public uint MouseEvent;
    }

    // --- handles and modes

    // Without mouse input, so that an app that restores the mode at exit turns the mouse off.
    static uint s_inputMode = 0x1E7, s_outputMode = 7;

    [DllImport(Kernel)] static extern int GetStdHandle(int id);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetStdHandle))] static int GetStdHandleImpl(int id) => id is >= -12 and <= -10 ? -9 - id : -1;

    [DllImport(Kernel)] static extern int CloseHandle(int handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(CloseHandle))] static int CloseHandleImpl(int handle) => 1;

    [DllImport(Kernel)] static extern int GetConsoleMode(int handle, uint* mode);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetConsoleMode))]
    static int GetConsoleModeImpl(int handle, uint* mode) { *mode = handle == 1 ? s_inputMode : s_outputMode; return 1; }

    [DllImport(Kernel)] static extern int SetConsoleMode(int handle, uint mode);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleMode))]
    static int SetConsoleModeImpl(int handle, uint mode)
    {
        if (handle != 1) { s_outputMode = mode; return 1; }
        uint changed = mode ^ s_inputMode;
        s_inputMode = mode;
        Console.TreatControlCAsInput = (mode & ProcessedInput) == 0;
        if ((changed & MouseInput) != 0) Write((mode & MouseInput) != 0 ? "\e[?1003h\e[?1006h" : "\e[?1006l\e[?1003l");
        return 1;
    }

    // --- output

    static readonly Lock s_output = new();
    static Coord s_cursor;
    static uint s_cursorSize = 25;
    static int s_cursorVisible = 1;

    static void Write(string text) => ConsolePal.WriteRaw(Encoding.UTF8.GetBytes(text));

    [DllImport(Kernel)] static extern int CreateConsoleScreenBuffer(uint access, uint share, int security, uint flags, int data);
    [UnmanagedCallersOnly(EntryPoint = nameof(CreateConsoleScreenBuffer))]
    static int CreateConsoleScreenBufferImpl(uint access, uint share, int security, uint flags, int data) => ScreenHandle;

    [DllImport(Kernel)] static extern int SetConsoleActiveScreenBuffer(int handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleActiveScreenBuffer))]
    static int SetConsoleActiveScreenBufferImpl(int handle)
    {
        Write(handle == ScreenHandle ? "\e[?1049h\e[H\e[2J" : "\e[0m\e[?25h\e[?1049l");
        return 1;
    }

    [DllImport(Kernel)] static extern int ReadConsoleOutput(int handle, CharInfo* cells, Coord* size, Coord* start, SmallRect* region);
    // There is no reading back from the terminal. The cells stay as they are.
    [UnmanagedCallersOnly(EntryPoint = nameof(ReadConsoleOutput))]
    static int ReadConsoleOutputImpl(int handle, CharInfo* cells, Coord* size, Coord* start, SmallRect* region) => 1;

    [DllImport(Kernel)] static extern int WriteConsoleOutput(int handle, CharInfo* cells, Coord* size, Coord* start, SmallRect* region);
    [UnmanagedCallersOnly(EntryPoint = nameof(WriteConsoleOutput))]
    static int WriteConsoleOutputImpl(int handle, CharInfo* cells, Coord* size, Coord* start, SmallRect* region)
    {
        int width = Math.Min(Math.Min(region->Right - region->Left + 1, size->X - start->X), Console.WindowWidth - region->Left);
        int height = Math.Min(Math.Min(region->Bottom - region->Top + 1, size->Y - start->Y), Console.WindowHeight - region->Top);
        if (width <= 0 || height <= 0) return 1;

        var text = new StringBuilder("\e[?25l");
        int attributes = -1;
        for (int y = 0; y < height; y++)
        {
            CharInfo* row = cells + (start->Y + y) * size->X + start->X;
            text.Append($"\e[{region->Top + y + 1};{region->Left + 1}H");
            for (int x = 0; x < width; x++)
            {
                if (row[x].Attributes != attributes)
                {
                    attributes = row[x].Attributes;
                    text.Append($"\e[{30 + ConsolePal.AnsiColor((ConsoleColor)(attributes & 15))};{40 + ConsolePal.AnsiColor((ConsoleColor)(attributes >> 4 & 15))}m");
                }
                char c = row[x].Char;
                text.Append(c < ' ' ? ' ' : c);
                // A wide character already covers the blank cell after it.
                if (IsWide(c) && x + 1 < width && row[x + 1].Char is '\0' or ' ') text.Append($"\e[{region->Top + y + 1};{region->Left + ++x + 2}H");
            }
        }
        lock (s_output) Write(text.Append("\e[0m").Append(CursorSequence()).ToString());
        return 1;
    }

    static bool IsWide(char c) => c is >= '\u1100' and <= '\u115f' or >= '\u2e80' and <= '\u303e' or >= '\u3041' and <= '\ua4cf'
        or >= '\uac00' and <= '\ud7a3' or >= '\uf900' and <= '\ufaff' or >= '\ufe30' and <= '\ufe6f' or >= '\uff00' and <= '\uff60' or >= '\uffe0' and <= '\uffe6';

    static string CursorSequence() => $"\e[{s_cursor.Y + 1};{s_cursor.X + 1}H\e[{(s_cursorSize > 50 ? 1 : 3)} q\e[?25{(s_cursorVisible != 0 ? 'h' : 'l')}";

    [DllImport(Kernel)] static extern int SetConsoleCursorPosition(int handle, Coord* position);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleCursorPosition))]
    static int SetConsoleCursorPositionImpl(int handle, Coord* position)
    {
        lock (s_output)
        {
            if (s_cursor.X == position->X && s_cursor.Y == position->Y) return 1;
            s_cursor = *position;
            Write(CursorSequence());
        }
        return 1;
    }

    [DllImport(Kernel)] static extern int GetConsoleCursorInfo(int handle, int* info);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetConsoleCursorInfo))]
    static int GetConsoleCursorInfoImpl(int handle, int* info) { info[0] = (int)s_cursorSize; info[1] = s_cursorVisible; return 1; }

    [DllImport(Kernel)] static extern int SetConsoleCursorInfo(int handle, int* info);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleCursorInfo))]
    static int SetConsoleCursorInfoImpl(int handle, int* info)
    {
        lock (s_output)
        {
            if (s_cursorSize == (uint)info[0] && s_cursorVisible == info[1]) return 1;
            (s_cursorSize, s_cursorVisible) = ((uint)info[0], info[1]);
            Write(CursorSequence());
        }
        return 1;
    }

    [DllImport(Kernel)] static extern int GetConsoleScreenBufferInfoEx(int handle, byte* info);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetConsoleScreenBufferInfoEx))]
    static int GetConsoleScreenBufferInfoExImpl(int handle, byte* info)
    {
        short width = (short)Console.WindowWidth, height = (short)Console.WindowHeight;
        var size = new Coord { X = width, Y = height };
        *(Coord*)(info + 4) = size;
        *(Coord*)(info + 8) = s_cursor;
        *(ushort*)(info + 12) = 7;
        *(SmallRect*)(info + 14) = new SmallRect { Right = (short)(width - 1), Bottom = (short)(height - 1) };
        *(Coord*)(info + 22) = size;
        return 1;
    }

    // The browser window decides the size.
    [DllImport(Kernel)] static extern int SetConsoleScreenBufferInfoEx(int handle, byte* info);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleScreenBufferInfoEx))] static int SetConsoleScreenBufferInfoExImpl(int handle, byte* info) => 1;

    [DllImport(Kernel)] static extern int SetConsoleWindowInfo(int handle, int absolute, SmallRect* window);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleWindowInfo))] static int SetConsoleWindowInfoImpl(int handle, int absolute, SmallRect* window) => 1;

    // A returned struct is an address passed first.
    [DllImport(Kernel)] static extern void GetLargestConsoleWindowSize(Coord* result, int handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetLargestConsoleWindowSize))]
    static void GetLargestConsoleWindowSizeImpl(Coord* result, int handle) => *result = new Coord { X = (short)Console.WindowWidth, Y = (short)Console.WindowHeight };

    // --- input

    static readonly Queue<InputRecord> s_records = [];
    static int s_buttons;
    static (long Time, int Button, int X, int Y) s_lastPress;

    [GeneratedRegex(@"^\e\[<(\d+);(\d+);(\d+)([Mm])")]
    private static partial Regex MouseReport { get; }

    [DllImport(Kernel)] static extern int GetNumberOfConsoleInputEvents(int handle, int* count);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetNumberOfConsoleInputEvents))]
    static int GetNumberOfConsoleInputEventsImpl(int handle, int* count)
    {
        lock (s_records) { while (ConsolePal.KeyAvailable) Decode(); *count = s_records.Count; }
        return 1;
    }

    [DllImport(Kernel)] static extern int FlushConsoleInputBuffer(int handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(FlushConsoleInputBuffer))]
    static int FlushConsoleInputBufferImpl(int handle)
    {
        lock (s_records) { while (ConsolePal.KeyAvailable) Decode(); s_records.Clear(); }
        return 1;
    }

    [DllImport(Kernel)] static extern int ReadConsoleInputW(int handle, InputRecord* records, int length, int* read);
    [UnmanagedCallersOnly(EntryPoint = nameof(ReadConsoleInputW))]
    static int ReadConsoleInputWImpl(int handle, InputRecord* records, int length, int* read)
    {
        lock (s_records)
        {
            while (s_records.Count == 0) Decode();
            int n = 0;
            while (n < length && s_records.TryDequeue(out records[n])) n++;
            *read = n;
        }
        return 1;
    }

    /// <summary>Turns the next key or mouse report into records, waiting for one if need be.</summary>
    static void Decode()
    {
        if (ConsolePal.TakeInput(MouseReport, "\e[<") is { } m)
        {
            int Part(int i) => int.Parse(m.Groups[i].ValueSpan);
            AddMouse(Part(1), Part(2) - 1, Part(3) - 1, m.Groups[4].Value == "m");
            return;
        }
        ConsoleKeyInfo key = ConsolePal.ReadKey(intercept: true);
        var record = new InputRecord { Type = 1, KeyDown = 1, Repeat = 1, VirtualKey = (ushort)key.Key, Char = key.KeyChar };
        if ((key.Modifiers & ConsoleModifiers.Alt) != 0) record.KeyModifiers |= 2;
        if ((key.Modifiers & ConsoleModifiers.Control) != 0) record.KeyModifiers |= 8;
        if ((key.Modifiers & ConsoleModifiers.Shift) != 0) record.KeyModifiers |= 16;
        s_records.Enqueue(record);
        // A terminal does not report releases. By then the modifiers are up too.
        record.KeyDown = 0;
        record.KeyModifiers = 0;
        s_records.Enqueue(record);
    }

    static void AddMouse(int code, int x, int y, bool release)
    {
        var record = new InputRecord { Type = 2, Mouse = new Coord { X = (short)x, Y = (short)y } };
        if ((code & 4) != 0) record.MouseModifiers |= 16;
        if ((code & 8) != 0) record.MouseModifiers |= 2;
        if ((code & 16) != 0) record.MouseModifiers |= 8;
        int button = (code & 3) switch { 0 => 1, 1 => 4, 2 => 2, _ => 0 };
        if ((code & 64) != 0)
        {
            record.MouseEvent = (code & 2) != 0 ? 8u : 4u;
            record.Buttons = s_buttons | ((code & 1) == 0 ? 120 : -120) << 16;
            s_records.Enqueue(record);
            return;
        }
        if ((code & 32) != 0) record.MouseEvent = 1;
        else if (release) s_buttons &= ~button;
        else
        {
            s_buttons |= button;
            long now = Environment.TickCount64;
            bool isDouble = s_lastPress.Button == button && s_lastPress.X == x && s_lastPress.Y == y && now - s_lastPress.Time < 500;
            if (isDouble) record.MouseEvent = 2;
            s_lastPress = isDouble ? default : (now, button, x, y);
        }
        record.Buttons = s_buttons;
        s_records.Enqueue(record);
    }

    // --- clipboard: this page's own, and copies also go to the browser's

    static readonly Lock s_clipboardLock = new();
    static nint s_clipboard;
    static int s_clipboardSize;

    [DllImport(User)] static extern int OpenClipboard(int window);
    [UnmanagedCallersOnly(EntryPoint = nameof(OpenClipboard))] static int OpenClipboardImpl(int window) => 1;
    [DllImport(User)] static extern int CloseClipboard();
    [UnmanagedCallersOnly(EntryPoint = nameof(CloseClipboard))] static int CloseClipboardImpl() => 1;
    [DllImport(User)] static extern int EmptyClipboard();
    [UnmanagedCallersOnly(EntryPoint = nameof(EmptyClipboard))] static int EmptyClipboardImpl() => 1;
    [DllImport(User)] static extern int IsClipboardFormatAvailable(uint format);
    // Terminal.Gui spells the library both ways, and names are case-sensitive here.
    [DllImport("User32.dll", EntryPoint = nameof(IsClipboardFormatAvailable))] static extern int IsClipboardFormatAvailable2(uint format);
    [UnmanagedCallersOnly(EntryPoint = nameof(IsClipboardFormatAvailable))] static int IsClipboardFormatAvailableImpl(uint format) => format == 13 ? 1 : 0;

    [DllImport(User)] static extern nint SetClipboardData(uint format, nint data);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetClipboardData))]
    static nint SetClipboardDataImpl(uint format, nint data)
    {
        string text = Marshal.PtrToStringUni(data) ?? "";
        lock (s_clipboardLock) (s_clipboard, s_clipboardSize) = (data, (text.Length + 1) * 2);
        Write($"\e]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\a");
        return data;
    }

    [DllImport(User)] static extern nint GetClipboardData(uint format);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetClipboardData))] static nint GetClipboardDataImpl(uint format) => s_clipboard;
    [DllImport(Kernel)] static extern int GlobalSize(nint handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalSize))] static int GlobalSizeImpl(nint handle) => handle == s_clipboard ? s_clipboardSize : 0;
    [DllImport(Kernel)] static extern nint GlobalLock(nint handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalLock))] static nint GlobalLockImpl(nint handle) => handle;
    [DllImport(Kernel)] static extern int GlobalUnlock(nint handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalUnlock))] static int GlobalUnlockImpl(nint handle) => 1;
}
