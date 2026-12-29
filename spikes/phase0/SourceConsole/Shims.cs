global using System.Collections.Generic;

namespace System
{
    // Stands in for the class the runtime repo generates from Strings.resx.
    internal static class SR
    {
        public const string ArgumentOutOfRange_ConsoleBufferBoundaries = "The value must be greater than or equal to zero and less than the console's buffer size in that dimension.";
        public const string ArgumentOutOfRange_ConsoleKey = "Console key values must be between 0 and 255 inclusive.";
        public const string Argument_InvalidOffLen = "Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.";
        public const string IO_TermInfoInvalid = "The terminfo database is invalid.";
        public const string IO_TermInfoInvalidMagicNumber = "The terminfo database has an invalid magic number: '{0}'.";
        public const string InvalidOperation_ConsoleKeyAvailableOnFile = "Cannot see if a key has been pressed when either application does not have a console or when console input has been redirected from a file. Try Console.In.Peek.";
        public const string InvalidOperation_PrintF = "The printf operation failed.";
        public const string NotSupported_UnreadableStream = "Stream does not support reading.";
        public const string NotSupported_UnseekableStream = "Stream does not support seeking.";
        public const string NotSupported_UnwritableStream = "Stream does not support writing.";
        public const string ObjectDisposed_FileClosed = "Cannot access a closed file.";
        public static string Format(string format, params object?[] args) => string.Format(format, args);
    }
}

namespace System.Runtime.InteropServices
{
    // Console.cs registers Ctrl+C through this type, and the framework's throws in a browser.
    // A type in this assembly wins over the referenced one, so upstream needs no edit.
    internal sealed class PosixSignalRegistration : IDisposable
    {
        static readonly List<(PosixSignal Signal, Action<PosixSignalContext> Handler)> s_handlers = [];
        readonly (PosixSignal, Action<PosixSignalContext>) _entry;
        PosixSignalRegistration((PosixSignal, Action<PosixSignalContext>) entry) => s_handlers.Add(_entry = entry);

        public static PosixSignalRegistration Create(PosixSignal signal, Action<PosixSignalContext> handler) => new((signal, handler));
        public void Dispose() => s_handlers.Remove(_entry);

        /// <summary>Runs the handlers; false if none cancelled the signal.</summary>
        internal static bool Raise(PosixSignal signal)
        {
            var context = new PosixSignalContext(signal);
            foreach (var (s, h) in s_handlers.ToArray()) if (s == signal) h(context);
            return context.Cancel;
        }
    }
}
