namespace System
{
    // Stands in for the class the runtime repo generates from Strings.resx.
    internal static class SR
    {
        public const string InvalidDirName = "The directory name '{0}' is invalid.";
        public const string InvalidDirName_NotExists = "The directory name '{0}' does not exist.";
        public const string InvalidEnumArgument = "The value of argument '{0}' ({1}) is invalid for Enum type '{2}'.";
        public const string FSW_BufferOverflow = "Too many changes at once in directory:{0}.";
        public const string FSW_WatchedDirectoryDeletedOrMoved = "The watched directory '{0}' was deleted or moved.";
        public static string Format(string format, params object?[] args) => string.Format(format, args);
    }
}
