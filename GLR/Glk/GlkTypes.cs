namespace GLR
{
    /// <summary>The styles of text. How they look is up to who shows it.</summary>
    public enum GlkStyle
    {
        Normal = 0,
        Emphasized = 1,
        Preformatted = 2,
        Header = 3,
        Subheader = 4,
        Alert = 5,
        Note = 6,
        BlockQuote = 7,

        /// <summary>What the player typed.</summary>
        Input = 8,

        User1 = 9,
        User2 = 10,
    }

    /// <summary>Keys that aren't a character, for <see cref="Glk.SendKey(GlkKey, GlkWindow?)"/>.</summary>
    public enum GlkKey : uint
    {
        Unknown = 0xFFFFFFFF,
        Left = 0xFFFFFFFE,
        Right = 0xFFFFFFFD,
        Up = 0xFFFFFFFC,
        Down = 0xFFFFFFFB,
        Return = 0xFFFFFFFA,
        Delete = 0xFFFFFFF9,
        Escape = 0xFFFFFFF8,
        Tab = 0xFFFFFFF7,
        PageUp = 0xFFFFFFF6,
        PageDown = 0xFFFFFFF5,
        Home = 0xFFFFFFF4,
        End = 0xFFFFFFF3,
        F1 = 0xFFFFFFEF,
        F2 = 0xFFFFFFEE,
        F3 = 0xFFFFFFED,
        F4 = 0xFFFFFFEC,
        F5 = 0xFFFFFFEB,
        F6 = 0xFFFFFFEA,
        F7 = 0xFFFFFFE9,
        F8 = 0xFFFFFFE8,
        F9 = 0xFFFFFFE7,
        F10 = 0xFFFFFFE6,
        F11 = 0xFFFFFFE5,
        F12 = 0xFFFFFFE4,
    }

    public enum GlkWindowKind
    {
        /// <summary>One that only arranges two others. Hosts don't see them.</summary>
        Pair = 1,

        /// <summary>An empty space.</summary>
        Blank = 2,

        /// <summary>Text that flows and scrolls: the story.</summary>
        TextBuffer = 3,

        /// <summary>A grid of characters, such as a status line.</summary>
        TextGrid = 4,
    }

    /// <summary>What a file is for.</summary>
    public enum GlkFileUsage
    {
        Data = 0,
        SavedGame = 1,
        Transcript = 2,

        /// <summary>The commands of the player.</summary>
        InputRecord = 3,
    }

    public enum GlkFileMode
    {
        Write = 1,
        Read = 2,
        ReadWrite = 3,
        WriteAppend = 5,
    }

    /// <summary>A piece of text in one style.</summary>
    public record GlkRun(string Text, GlkStyle Style);

    /// <summary>A file that the player should choose.</summary>
    public record GlkFileRequest(GlkFileUsage Usage, GlkFileMode Mode);

    /// <summary>Something that a game waited for.</summary>
    internal readonly record struct GlkEvent(uint Type, uint Window = 0, uint Value1 = 0, uint Value2 = 0)
    {
        public const uint Timer = 1;
        public const uint Key = 2;
        public const uint Line = 3;
        public const uint Arrange = 5;
    }
}
