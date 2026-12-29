using System.Text;

namespace GLR
{
    /// <summary>A window of a game. It isn't on any screen: it's text for the host to show.</summary>
    public class GlkWindow
    {
        private List<GlkRun> runs = [];
        private StringBuilder currentRun = new();


        // of a text grid
        private Cell[] cells = [];
        private int cursorX;
        private int cursorY;

        internal GlkWindow(uint id, uint rock, GlkWindowKind kind, uint streamId)
        {
            Id = id;
            Rock = rock;
            Kind = kind;
            Stream = new GlkWindowStream(streamId, this);
        }

        /// <summary>A number that no other window of the game has or had.</summary>
        public uint Id { get; }

        /// <summary>A number from the game, by which it knows the window.</summary>
        public uint Rock { get; }

        public GlkWindowKind Kind { get; }

        /// <summary>The style that text is printed in now.</summary>
        public GlkStyle Style { get; private set; }

        /// <summary>The size in characters, as the game arranged it.</summary>
        public int Width { get; private set; }

        public int Height { get; private set; }

        /// <summary>Where it starts on the screen, in characters.</summary>
        public int Left { get; private set; }

        public int Top { get; private set; }

        /// <summary>Whether a text buffer was cleared since the game last had input, before what's in <see cref="Text"/>.</summary>
        public bool WasCleared { get; private set; }

        /// <summary>
        /// What was printed in a text buffer since the game last had input. A line that the player typed is at its start, in the
        /// style <see cref="GlkStyle.Input"/>, unless the game doesn't want it shown.
        /// </summary>
        public IReadOnlyList<GlkRun> Text
        {
            get
            {
                EndRun();

                return runs;
            }
        }

        /// <summary>Whether the game waits for a line here.</summary>
        public bool WantsLine => LineRequest != null;

        /// <summary>Whether the game waits for a key here.</summary>
        public bool WantsKey { get; internal set; }

        /// <summary>What the line that the player is going to type starts with.</summary>
        public string InitialLine => LineRequest?.InitialText ?? "";

        internal GlkWindowStream Stream { get; set; }

        /// <summary>What it belongs to.</summary>
        internal Glk? Glk { get; set; }

        internal GlkPair? Parent { get; set; }

        internal GlkLineRequest? LineRequest { get; set; }

        internal bool WantsUniKey { get; set; }

        /// <summary>Whether a line that the player types is shown.</summary>
        internal bool EchoesLines { get; set; } = true;

        /// <summary>Keys that end a line, besides Return.</summary>
        internal uint[] Terminators { get; set; } = [];

        /// <summary>A line of a text grid. Spaces at its end aren't there.</summary>
        public IReadOnlyList<GlkRun> GetLine(int row)
        {
            Span<Cell> line = cells.AsSpan(row * Width, Width);
            int end = line.Length;

            while (end > 0 && line[end - 1].Character == ' ')
            {
                end--;
            }

            List<GlkRun> found = [];

            for (int start = 0; start < end;)
            {
                GlkStyle lineStyle = line[start].Style;
                StringBuilder text = new();

                for (; start < end && line[start].Style == lineStyle; start++)
                {
                    Append(text, line[start].Character);
                }

                found.Add(new GlkRun(text.ToString(), lineStyle));
            }

            return found;
        }

        /// <summary>The text of a line of a text grid.</summary>
        public string GetLineText(int row) => string.Concat(GetLine(row).Select(run => run.Text));

        /// <summary>
        /// A copy with the same contents. It still refers to the same windows and stream, until <see cref="UpdateReferences"/>.
        /// </summary>
        internal GlkWindow Copy()
        {
            GlkWindow copy = (GlkWindow)MemberwiseClone();

            copy.runs = [.. runs];
            copy.currentRun = new StringBuilder(currentRun.ToString());
            copy.cells = (Cell[])cells.Clone();

            return copy;
        }

        /// <summary>Has a copy refer to other copies.</summary>
        internal virtual void UpdateReferences(Dictionary<GlkWindow, GlkWindow> copies)
        {
            Parent = Parent == null ? null : (GlkPair)copies[Parent];
        }

        internal virtual void Arrange(int left, int top, int width, int height)
        {
            Left = left;
            Top = top;

            if (Kind == GlkWindowKind.TextGrid && (width != Width || height != Height))
            {
                Cell[] resized = MakeCells(width * height);

                for (int row = 0; row < Math.Min(height, Height); row++)
                {
                    cells.AsSpan(row * Width, Math.Min(width, Width)).CopyTo(resized.AsSpan(row * width));
                }

                cells = resized;
            }

            Width = width;
            Height = height;
        }

        internal void SetStyle(GlkStyle newStyle)
        {
            if (newStyle != Style)
            {
                EndRun();
                Style = newStyle;
            }
        }

        internal void Put(uint character)
        {
            if (Kind == GlkWindowKind.TextBuffer)
            {
                Append(currentRun, character);
                Glk?.TextPrinted?.Invoke(this, character);
            }
            else if (Kind == GlkWindowKind.TextGrid)
            {
                PutInGrid(character);
            }
        }

        internal void MoveCursor(uint x, uint y)
        {
            cursorX = (int)Math.Min(x, int.MaxValue);
            cursorY = (int)Math.Min(y, int.MaxValue);
        }

        internal void Clear()
        {
            currentRun.Clear();
            runs.Clear();

            WasCleared = true;
            cells = MakeCells(cells.Length);
            cursorX = 0;
            cursorY = 0;
        }

        /// <summary>Shows a line that the player typed.</summary>
        internal void EchoLine(string line)
        {
            GlkStyle before = Style;

            Stream.SetStyle(GlkStyle.Input);

            foreach (Rune rune in line.EnumerateRunes())
            {
                Stream.Put((uint)rune.Value);
            }

            Stream.Put('\n');
            Stream.SetStyle(before);
        }

        /// <summary>To be called when the game goes on: what was printed before has been seen.</summary>
        internal void StartTurn()
        {
            currentRun.Clear();
            runs.Clear();
            WasCleared = false;
        }

        /// <summary>Writes what a <see cref="MachineState"/> has of it, besides its numbers and the windows around it.</summary>
        internal virtual void Write(BinaryWriter writer)
        {
            writer.Write(Left);
            writer.Write(Top);
            writer.Write(Width);
            writer.Write(Height);
            writer.Write(WasCleared);

            writer.WriteList(Text, run =>
            {
                writer.Write(run.Text);
                writer.Write((int)run.Style);
            });

            writer.Write((int)Style);

            writer.WriteList(cells, cell =>
            {
                writer.Write(cell.Character);
                writer.Write((byte)cell.Style);
            });

            writer.Write(cursorX);
            writer.Write(cursorY);

            writer.Write(LineRequest != null);

            if (LineRequest != null)
            {
                writer.Write(LineRequest.Address);
                writer.Write(LineRequest.MaxLength);
                writer.Write(LineRequest.IsUni);
                writer.Write(LineRequest.InitialText);
            }

            writer.Write(WantsKey);
            writer.Write(WantsUniKey);
            writer.Write(EchoesLines);
            writer.WriteList(Terminators, writer.Write);
        }

        /// <summary>Reads a window. A pair doesn't have its windows yet: see <see cref="GlkPair.Attach"/>.</summary>
        internal static GlkWindow Read(BinaryReader reader)
        {
            GlkWindowKind kind = (GlkWindowKind)reader.ReadInt32();
            uint id = reader.ReadUInt32();
            uint rock = reader.ReadUInt32();
            uint streamId = reader.ReadUInt32();

            GlkWindow window = kind == GlkWindowKind.Pair ? new GlkPair(id, streamId) : new GlkWindow(id, rock, kind, streamId);

            window.ReadContents(reader);

            return window;
        }

        protected virtual void ReadContents(BinaryReader reader)
        {
            Left = reader.ReadInt32();
            Top = reader.ReadInt32();
            Width = reader.ReadInt32();
            Height = reader.ReadInt32();
            WasCleared = reader.ReadBoolean();

            runs = [.. reader.ReadList(() => new GlkRun(reader.ReadString(), (GlkStyle)reader.ReadInt32()))];
            Style = (GlkStyle)reader.ReadInt32();

            cells = reader.ReadList(() => new Cell(reader.ReadUInt32(), (GlkStyle)reader.ReadByte()));
            cursorX = reader.ReadInt32();
            cursorY = reader.ReadInt32();

            LineRequest = reader.ReadBoolean()
                ? new GlkLineRequest(reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadBoolean(), reader.ReadString())
                : null;

            WantsKey = reader.ReadBoolean();
            WantsUniKey = reader.ReadBoolean();
            EchoesLines = reader.ReadBoolean();
            Terminators = reader.ReadList(reader.ReadUInt32);
        }

        private void PutInGrid(uint character)
        {
            if (cursorX >= Width)
            {
                cursorX = 0;
                cursorY++;
            }

            if (character == '\n')
            {
                cursorX = 0;
                cursorY++;

                return;
            }

            if (cursorY < Height)
            {
                cells[cursorY * Width + cursorX] = new Cell(character, Style);
            }

            cursorX++;
        }

        private void EndRun()
        {
            if (currentRun.Length > 0)
            {
                runs.Add(new GlkRun(currentRun.ToString(), Style));
                currentRun.Clear();
            }
        }

        internal static void Append(StringBuilder text, uint character)
        {
            if (character < char.MaxValue && !char.IsSurrogate((char)character))
            {
                text.Append((char)character);
            }
            else
            {
                text.Append(Rune.IsValid(character) ? new Rune(character) : Rune.ReplacementChar);
            }
        }

        private static Cell[] MakeCells(int count)
        {
            Cell[] made = new Cell[count];

            Array.Fill(made, new Cell(' ', GlkStyle.Normal));

            return made;
        }

        private readonly record struct Cell(uint Character, GlkStyle Style);
    }

    /// <summary>A line that a game waits for, and where it goes in its memory.</summary>
    internal record GlkLineRequest(uint Address, uint MaxLength, bool IsUni, string InitialText);

    /// <summary>Two windows (or pairs of them) that share a space.</summary>
    internal class GlkPair : GlkWindow
    {
        private const uint DirectionMask = 0x0F;
        private const uint LeftSide = 0;
        private const uint AboveSide = 2;
        private const uint BelowSide = 3;
        private const uint ProportionalFlag = 0x20;

        public GlkPair(uint id, uint streamId, GlkWindow first, GlkWindow second, uint method, uint size)
            : base(id, 0, GlkWindowKind.Pair, streamId)
        {
            First = first;
            Second = second;
            Method = method;
            Size = size;
            Key = second;
        }

        /// <summary>One without its windows, until <see cref="Attach"/>.</summary>
        public GlkPair(uint id, uint streamId)
            : base(id, 0, GlkWindowKind.Pair, streamId)
        {
            First = null!;
            Second = null!;
        }

        /// <summary>The one that gets the space that's left.</summary>
        public GlkWindow First { get; private set; }

        /// <summary>The one whose size is set.</summary>
        public GlkWindow Second { get; private set; }

        public uint Method { get; private set; }

        public uint Size { get; private set; }

        /// <summary>The window that a fixed size is for. Without it, the size is zero.</summary>
        public GlkWindow? Key { get; set; }

        private static bool IsVertical(uint method) => (method & DirectionMask) is AboveSide or BelowSide;

        /// <summary>Whether the second one is at the left or top.</summary>
        private static bool IsSecondBefore(uint method) => (method & DirectionMask) is LeftSide or AboveSide;

        public void Attach(GlkWindow first, GlkWindow second, GlkWindow? key)
        {
            First = first;
            Second = second;
            Key = key;

            first.Parent = this;
            second.Parent = this;
        }

        public GlkWindow GetSibling(GlkWindow child) => child == First ? Second : First;

        public void Replace(GlkWindow child, GlkWindow replacement)
        {
            if (child == First)
            {
                First = replacement;
            }
            else
            {
                Second = replacement;
            }

            replacement.Parent = this;
        }

        public void SetArrangement(uint method, uint size, GlkWindow? key)
        {
            if (IsVertical(method) != IsVertical(Method))
            {
                return;
            }

            // Both stay where they are, but the size is now for the other one
            if (IsSecondBefore(method) != IsSecondBefore(Method))
            {
                (First, Second) = (Second, First);
            }

            Method = method;
            Size = size;
            Key = key ?? Key;
        }

        internal override void UpdateReferences(Dictionary<GlkWindow, GlkWindow> copies)
        {
            base.UpdateReferences(copies);

            First = copies[First];
            Second = copies[Second];
            Key = Key == null ? null : copies[Key];
        }

        internal override void Write(BinaryWriter writer)
        {
            base.Write(writer);

            writer.Write(Method);
            writer.Write(Size);
        }

        protected override void ReadContents(BinaryReader reader)
        {
            base.ReadContents(reader);

            Method = reader.ReadUInt32();
            Size = reader.ReadUInt32();
        }

        internal override void Arrange(int left, int top, int width, int height)
        {
            base.Arrange(left, top, width, height);

            bool isVertical = IsVertical(Method);
            int total = isVertical ? height : width;

            long wanted = (Method & ProportionalFlag) != 0
                ? (long)total * Size / 100
                : Key?.Kind is GlkWindowKind.TextBuffer or GlkWindowKind.TextGrid ? Size : 0;

            int second = (int)Math.Clamp(wanted, 0, total);
            int first = total - second;

            int firstStart = IsSecondBefore(Method) ? second : 0;
            int secondStart = IsSecondBefore(Method) ? 0 : first;

            if (isVertical)
            {
                First.Arrange(left, top + firstStart, width, first);
                Second.Arrange(left, top + secondStart, width, second);
            }
            else
            {
                First.Arrange(left + firstStart, top, first, height);
                Second.Arrange(left + secondStart, top, second, height);
            }
        }
    }
}
