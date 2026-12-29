using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace System;

/// <summary>
/// The parts of the Windows console that apps call directly, on xterm.js. The declarations put a function in the
/// runtime's table of native functions; the exported methods are what runs. Small structs are passed by address.
/// </summary>
internal static unsafe partial class Win32
{
    const string Kernel = "kernel32.dll", User = "user32.dll";
    const int ScreenHandle = 4;
    const uint ProcessedInput = 1, MouseInput = 0x10, VirtualTerminalInput = 0x200;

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

    [DllImport(Kernel)] static extern int SetStdHandle(int id, int handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetStdHandle))] static int SetStdHandleImpl(int id, int handle) => 1;

    // Everything is UTF-8 or UTF-16 here.
    [DllImport(Kernel)] static extern int SetConsoleCP(uint codePage);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleCP))] static int SetConsoleCPImpl(uint codePage) => 1;
    [DllImport(Kernel)] static extern int SetConsoleOutputCP(uint codePage);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetConsoleOutputCP))] static int SetConsoleOutputCPImpl(uint codePage) => 1;

    // The window that Windows Terminal gives its apps. Its class name is how they know that the terminal understands ANSI.
    [DllImport(Kernel)] static extern nint GetConsoleWindow();
    [UnmanagedCallersOnly(EntryPoint = nameof(GetConsoleWindow))] static nint GetConsoleWindowImpl() => 1;
    [DllImport(User)] static extern int GetClassName(nint window, char* name, int length);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetClassName))]
    static int GetClassNameImpl(nint window, char* name, int length)
    {
        const string ClassName = "PseudoConsoleWindow";
        if (window != 1 || length <= ClassName.Length) return 0;
        ClassName.CopyTo(new Span<char>(name, length));
        name[ClassName.Length] = '\0';
        return ClassName.Length;
    }

    [DllImport(Kernel)] static extern int CloseHandle(int handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(CloseHandle))] static int CloseHandleImpl(int handle) => 1;

    [DllImport(Kernel)] static extern uint GetLastError();
    [UnmanagedCallersOnly(EntryPoint = nameof(GetLastError))] static uint GetLastErrorImpl() => 0;

    // Only used for CONIN$ and CONOUT$ when the standard handles are redirected.
    [DllImport(Kernel)] static extern int CreateFileW(char* name, uint access, uint share, int security, uint disposition, uint flags, int template);
    [UnmanagedCallersOnly(EntryPoint = nameof(CreateFileW))]
    static int CreateFileWImpl(char* name, uint access, uint share, int security, uint disposition, uint flags, int template) => -1;

    // --- a shell in a pane: a program that says there is none, and ends

    const int ProcessHandle = 1001, ThreadHandle = 1002, PseudoConsole = 1003;
    static int s_paneOutput;

    [DllImport(Kernel)] static extern int CreatePipe(int* read, int* write, void* security, uint size);
    [UnmanagedCallersOnly(EntryPoint = nameof(CreatePipe))]
    static int CreatePipeImpl(int* read, int* write, void* security, uint size)
    {
        // The browser has no pipes. A file does here, because everything is written before anyone reads.
        try
        {
            string path = Path.GetTempFileName();
            *write = TakeHandle(File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite));
            *read = TakeHandle(File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return 1;
        }
        catch (IOException) { return 0; }
    }

    // The caller closes it.
    static int TakeHandle(SafeFileHandle file)
    {
        int handle = (int)file.DangerousGetHandle();
        file.SetHandleAsInvalid();
        return handle;
    }

    [DllImport(Kernel)] static extern int CreatePseudoConsole(Coord* size, int input, int output, uint flags, int* console);
    [UnmanagedCallersOnly(EntryPoint = nameof(CreatePseudoConsole))]
    static int CreatePseudoConsoleImpl(Coord* size, int input, int output, uint flags, int* console)
    {
        s_paneOutput = output;
        *console = PseudoConsole;
        return 0;
    }
    [DllImport(Kernel)] static extern int ResizePseudoConsole(int console, Coord* size);
    [UnmanagedCallersOnly(EntryPoint = nameof(ResizePseudoConsole))] static int ResizePseudoConsoleImpl(int console, Coord* size) => 0;
    [DllImport(Kernel)] static extern void ClosePseudoConsole(int console);
    [UnmanagedCallersOnly(EntryPoint = nameof(ClosePseudoConsole))] static void ClosePseudoConsoleImpl(int console) { }

    [DllImport(Kernel)] static extern int InitializeProcThreadAttributeList(int list, int count, int flags, int* size);
    [UnmanagedCallersOnly(EntryPoint = nameof(InitializeProcThreadAttributeList))]
    static int InitializeProcThreadAttributeListImpl(int list, int count, int flags, int* size) { *size = 64; return list != 0 ? 1 : 0; }
    [DllImport(Kernel)] static extern int UpdateProcThreadAttribute(int list, uint flags, int attribute, int value, int size, int previous, int returned);
    [UnmanagedCallersOnly(EntryPoint = nameof(UpdateProcThreadAttribute))]
    static int UpdateProcThreadAttributeImpl(int list, uint flags, int attribute, int value, int size, int previous, int returned) => 1;
    [DllImport(Kernel)] static extern int DeleteProcThreadAttributeList(int list);
    [UnmanagedCallersOnly(EntryPoint = nameof(DeleteProcThreadAttributeList))] static int DeleteProcThreadAttributeListImpl(int list) => 1;

    // Only for a pane. Without one the caller learns that the program can't start.
    [DllImport(Kernel)] static extern int CreateProcess(char* app, char* command, int process, int thread, int inherit, uint flags, int environment, char* folder, int startup, int* result);
    [UnmanagedCallersOnly(EntryPoint = nameof(CreateProcess))]
    static int CreateProcessImpl(char* app, char* command, int process, int thread, int inherit, uint flags, int environment, char* folder, int startup, int* result)
    {
        if (s_paneOutput == 0) return 0;
        ReadOnlySpan<byte> text = "Other programs, such as a shell, can't run in a browser.\r\n"u8;
        using (var file = new SafeFileHandle(s_paneOutput, ownsHandle: false)) RandomAccess.Write(file, text, 0);
        s_paneOutput = 0;
        (result[0], result[1], result[2], result[3]) = (ProcessHandle, ThreadHandle, 2, 2);
        return 1;
    }
    [DllImport(Kernel)] static extern int GetExitCodeProcess(int process, uint* code);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetExitCodeProcess))] static int GetExitCodeProcessImpl(int process, uint* code) { *code = 1; return 1; }
    [DllImport(Kernel)] static extern int TerminateProcess(int process, uint code);
    [UnmanagedCallersOnly(EntryPoint = nameof(TerminateProcess))] static int TerminateProcessImpl(int process, uint code) => 1;

    // How the Vanara library asks whether this is 64-bit Windows. It isn't.
    [DllImport(Kernel)] static extern uint GetSystemWow64Directory(char* buffer, uint size);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetSystemWow64Directory))] static uint GetSystemWow64DirectoryImpl(char* buffer, uint size) => 0;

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
    static (int Width, int Height) s_size;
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
        while (true)
        {
            lock (s_records)
            {
                CheckSize();
                if (s_records.Count == 0 && ConsolePal.KeyAvailable) Decode();
                if (s_records.Count > 0)
                {
                    int n = 0;
                    while (n < length && s_records.TryDequeue(out records[n])) n++;
                    *read = n;
                    return 1;
                }
            }
            // Not while holding the lock: WriteConsoleInput may be what ends the wait.
            ConsolePal.WaitForInput(250);
        }
    }

    // The same function for apps that leave the W to the runtime, which does not add it here.
    [DllImport(Kernel)] static extern int ReadConsoleInput(int handle, InputRecord* records, int length, int* read);
    [UnmanagedCallersOnly(EntryPoint = nameof(ReadConsoleInput))]
    static int ReadConsoleInputImpl(int handle, InputRecord* records, int length, int* read) =>
        ((delegate* unmanaged<int, InputRecord*, int, int*, int>)&ReadConsoleInputWImpl)(handle, records, length, read);

    [DllImport(Kernel)] static extern int WriteConsoleInputW(int handle, InputRecord* records, int length, int* written);
    [UnmanagedCallersOnly(EntryPoint = nameof(WriteConsoleInputW))]
    static int WriteConsoleInputWImpl(int handle, InputRecord* records, int length, int* written)
    {
        lock (s_records) for (int i = 0; i < length; i++) s_records.Enqueue(records[i]);
        *written = length;
        ConsolePal.WakeReaders();
        return 1;
    }

    [DllImport(Kernel)] static extern uint WaitForSingleObject(int handle, uint timeoutMs);
    [UnmanagedCallersOnly(EntryPoint = nameof(WaitForSingleObject))]
    static uint WaitForSingleObjectImpl(int handle, uint timeoutMs)
    {
        const uint Timeout = 0x102;
        if (handle != 1) return 0;
        long end = timeoutMs == uint.MaxValue ? long.MaxValue : Environment.TickCount64 + timeoutMs;
        while (true)
        {
            lock (s_records) { CheckSize(); if (s_records.Count > 0) return 0; }
            long left = end - Environment.TickCount64;
            if (ConsolePal.WaitForInput((int)Math.Clamp(left, 0, 250))) return 0;
            if (left <= 0) return Timeout;
        }
    }

    static void CheckSize()
    {
        var size = (Console.WindowWidth, Console.WindowHeight);
        if (size == s_size) return;
        bool first = s_size == default;
        s_size = size;
        if (!first)
            s_records.Enqueue(new InputRecord { Type = 4, Mouse = new Coord { X = (short)size.WindowWidth, Y = (short)size.WindowHeight } });
    }

    // Fails, so that apps read keys through System.Console instead.
    [DllImport(Kernel)] static extern int PeekConsoleInputW(int handle, InputRecord* records, int length, int* read);
    [UnmanagedCallersOnly(EntryPoint = nameof(PeekConsoleInputW))]
    static int PeekConsoleInputWImpl(int handle, InputRecord* records, int length, int* read) { *read = 0; return 0; }

    /// <summary>Turns the next key or mouse report into records, waiting for one if need be.</summary>
    static void Decode()
    {
        if ((s_inputMode & VirtualTerminalInput) != 0)
        {
            // The app decodes sequences itself, and takes an escape that ends a read for the Esc key.
            string text = ConsolePal.TakeAll();
            if (text == "\e" && ConsolePal.WaitForInput(20)) text += ConsolePal.TakeAll();
            foreach (char c in text) s_records.Enqueue(new InputRecord { Type = 1, KeyDown = 1, Repeat = 1, Char = c });
            return;
        }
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

    // --- locks, which SkiaSharp uses on Windows. The first field holds the object to lock.

    [DllImport(Kernel)] static extern int InitializeCriticalSectionEx(nint* section, uint spins, uint flags);
    [UnmanagedCallersOnly(EntryPoint = nameof(InitializeCriticalSectionEx))]
    static int InitializeCriticalSectionExImpl(nint* section, uint spins, uint flags) { *section = GCHandle.ToIntPtr(GCHandle.Alloc(new object())); return 1; }
    [DllImport(Kernel)] static extern void DeleteCriticalSection(nint* section);
    [UnmanagedCallersOnly(EntryPoint = nameof(DeleteCriticalSection))] static void DeleteCriticalSectionImpl(nint* section) => GCHandle.FromIntPtr(*section).Free();
    [DllImport(Kernel)] static extern void EnterCriticalSection(nint* section);
    [UnmanagedCallersOnly(EntryPoint = nameof(EnterCriticalSection))] static void EnterCriticalSectionImpl(nint* section) => Monitor.Enter(GCHandle.FromIntPtr(*section).Target!);
    [DllImport(Kernel)] static extern void LeaveCriticalSection(nint* section);
    [UnmanagedCallersOnly(EntryPoint = nameof(LeaveCriticalSection))] static void LeaveCriticalSectionImpl(nint* section) => Monitor.Exit(GCHandle.FromIntPtr(*section).Target!);

    // SkiaSharp looks for its library with these before it takes the one built into the site.
    [DllImport(Kernel)] static extern nint LoadLibraryW(char* name);
    [UnmanagedCallersOnly(EntryPoint = nameof(LoadLibraryW))] static nint LoadLibraryWImpl(char* name) => 0;
    [DllImport(Kernel)] static extern nint GetProcAddress(nint library, byte* name);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetProcAddress))] static nint GetProcAddressImpl(nint library, byte* name) => 0;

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
    [UnmanagedCallersOnly(EntryPoint = nameof(IsClipboardFormatAvailable))] static int IsClipboardFormatAvailableImpl(uint format) => format == 13 ? 1 : 0;

    [DllImport(User)] static extern nint SetClipboardData(uint format, nint data);
    [UnmanagedCallersOnly(EntryPoint = nameof(SetClipboardData))]
    static nint SetClipboardDataImpl(uint format, nint data)
    {
        if (format != 13) return data;
        string text = Marshal.PtrToStringUni(data) ?? "";
        lock (s_clipboardLock) (s_clipboard, s_clipboardSize) = (data, (text.Length + 1) * 2);
        Write($"\e]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\a");
        return data;
    }

    [DllImport(User)] static extern nint GetClipboardData(uint format);
    [UnmanagedCallersOnly(EntryPoint = nameof(GetClipboardData))] static nint GetClipboardDataImpl(uint format) => format == 13 ? s_clipboard : 0;
    [DllImport(User)] static extern uint RegisterClipboardFormatW(char* name);
    [UnmanagedCallersOnly(EntryPoint = nameof(RegisterClipboardFormatW))] static uint RegisterClipboardFormatWImpl(char* name) => 0xC001;
    [DllImport(Kernel)] static extern nint GlobalAlloc(uint flags, nuint size);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalAlloc))] static nint GlobalAllocImpl(uint flags, nuint size) => (nint)NativeMemory.AllocZeroed(size);
    [DllImport(Kernel)] static extern nint GlobalFree(nint handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalFree))] static nint GlobalFreeImpl(nint handle) { NativeMemory.Free((void*)handle); return 0; }
    [DllImport(Kernel)] static extern int GlobalSize(nint handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalSize))] static int GlobalSizeImpl(nint handle) => handle == s_clipboard ? s_clipboardSize : 0;
    [DllImport(Kernel)] static extern nint GlobalLock(nint handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalLock))] static nint GlobalLockImpl(nint handle) => handle;
    [DllImport(Kernel)] static extern int GlobalUnlock(nint handle);
    [UnmanagedCallersOnly(EntryPoint = nameof(GlobalUnlock))] static int GlobalUnlockImpl(nint handle) => 1;
}
