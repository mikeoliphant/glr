using System.Text;

namespace GLR
{
    /// <summary>
    /// The input and output of a game: windows, which are text for the host to show, what the game waits for, and its files. It's an
    /// implementation of Glk 0.7.6 without graphics, sound, mouse and hyperlinks, which games are told.
    /// </summary>
    public partial class Glk
    {
        private readonly GlulxMachine machine;
        private readonly GlulxMemory memory;

        // in the order in which they were made
        private readonly List<GlkWindow> windows = [];
        private readonly List<GlkStream> streams = [];
        private readonly List<GlkFileReference> fileReferences = [];

        private readonly Queue<GlkEvent> events = new();

        private uint lastId;
        private GlkWindow? root;
        private GlkStream? currentStream;

        private Waiting waiting;

        // whether what was printed before the game waited is forgotten already
        private bool hasStartedTurn;

        // where the event goes that the game waits for
        private uint eventAddress;

        // the file that the game wants the player to choose, and what was chosen
        private uint fileUsage;
        private uint fileRock;
        private bool isFileChosen;
        private string? chosenFile;

        internal Glk(GlulxMachine machine)
        {
            this.machine = machine;
            memory = machine.Memory;
        }

        private enum Waiting
        {
            Nothing,
            Event,
            File,
        }

        /// <summary>Where the game's files are. In memory, unless this is set.</summary>
        public IGlkFiles Files { get; set; } = new MemoryFiles();

        /// <summary>
        /// Called for each character that's printed in a text buffer, while the machine is running: <see cref="GlulxMachine.GetCalls"/> then
        /// says what printed it. Not part of a state.
        /// </summary>
        public Action<GlkWindow, uint>? TextPrinted { get; set; }

        /// <summary>The size in characters of the space for all windows together.</summary>
        public int ScreenWidth { get; private set; } = 80;

        public int ScreenHeight { get; private set; } = 50;

        /// <summary>The windows of the game, in the order in which it opened them.</summary>
        public IEnumerable<GlkWindow> Windows => windows.Where(window => window.Kind != GlkWindowKind.Pair);

        /// <summary>The window in which the game waits for a line, or else for a key. Null if it waits for neither.</summary>
        public GlkWindow? InputWindow => windows.Find(window => window.WantsLine) ?? windows.Find(window => window.WantsKey);

        /// <summary>The file that the game waits for the player to choose. Null if it doesn't.</summary>
        public GlkFileRequest? FileRequest { get; private set; }

        /// <summary>How often the game wants <see cref="SendTimer"/>. Zero for never.</summary>
        public TimeSpan TimerInterval { get; private set; }

        internal bool IsWaiting => waiting != Waiting.Nothing;

        internal StopReason WaitReason => waiting == Waiting.File ? StopReason.File : StopReason.Input;

        /// <summary>Changes the space for the windows. The game is told, and usually draws its status line again.</summary>
        public void SetScreenSize(int width, int height)
        {
            if (width == ScreenWidth && height == ScreenHeight)
            {
                return;
            }

            ScreenWidth = width;
            ScreenHeight = height;

            ArrangeWindows();

            if (root != null)
            {
                events.Enqueue(new GlkEvent(GlkEvent.Arrange));
            }
        }

        /// <summary>Gives the game a line that the player typed.</summary>
        /// <param name="window">The window, if the game waits for lines in several.</param>
        /// <param name="terminator">The key that ended it, if it isn't Return.</param>
        public void SendLine(string line, GlkWindow? window = null, GlkKey? terminator = null)
        {
            window ??= windows.Find(each => each.WantsLine);

            if (window is not { WantsLine: true })
            {
                throw new InvalidOperationException("The game doesn't wait for a line.");
            }

            StartTurn();

            events.Enqueue(FinishLine(window, line, (uint)(terminator ?? 0)));
        }

        /// <summary>Gives the game a character that the player typed, when it waits for a key.</summary>
        public void SendKey(Rune character, GlkWindow? window = null)
        {
            window = FindKeyWindow(window);

            uint value = character.Value is '\n' or '\r' ? (uint)GlkKey.Return : (uint)character.Value;

            SendKey(window, value > byte.MaxValue && value < (uint)GlkKey.F12 && !window.WantsUniKey ? '?' : value);
        }

        /// <summary>Gives the game a key that isn't a character, when it waits for one.</summary>
        public void SendKey(GlkKey key, GlkWindow? window = null) => SendKey(FindKeyWindow(window), (uint)key);

        /// <summary>To be called at every <see cref="TimerInterval"/> while the game waits.</summary>
        public void SendTimer()
        {
            if (TimerInterval > TimeSpan.Zero && !events.Any(each => each.Type == GlkEvent.Timer))
            {
                StartTurn();
                events.Enqueue(new GlkEvent(GlkEvent.Timer));
            }
        }

        /// <summary>Answers <see cref="FileRequest"/>.</summary>
        /// <param name="name">A name for <see cref="Files"/>, or null if the player doesn't want to.</param>
        public void SendFile(string? name)
        {
            if (waiting != Waiting.File)
            {
                throw new InvalidOperationException("The game doesn't wait for a file.");
            }

            isFileChosen = true;
            chosenFile = name;
        }

        /// <summary>The extension that is usual for a file, such as ".glksave".</summary>
        public static string GetExtension(GlkFileUsage usage) => GlkFileReference.GetExtension(usage);

        /// <summary>Goes on with a call that had to wait, if what it waited for is here.</summary>
        internal bool TryFinishWaiting(out uint result)
        {
            result = 0;

            if (waiting == Waiting.File && isFileChosen)
            {
                waiting = Waiting.Nothing;
                StartTurn();
                FileRequest = null;
                isFileChosen = false;

                result = chosenFile == null ? 0 : AddFileReference(chosenFile, fileUsage, fileRock);

                return true;
            }

            if (waiting == Waiting.Event && events.TryDequeue(out GlkEvent found))
            {
                waiting = Waiting.Nothing;
                StartTurn();
                WriteEvent(eventAddress, found);

                return true;
            }

            return !IsWaiting;
        }

        internal GlkStream? FindStream(uint id) => id == 0 ? null : streams.Find(stream => stream.Id == id);

        /// <summary>Prints a character in the current stream, if there's one.</summary>
        internal void PutCharacter(uint character) => currentStream?.Put(character);

        /// <summary>To be called when the game is over.</summary>
        internal void Finish() => WriteFiles();

        private void SendKey(GlkWindow window, uint key)
        {
            StartTurn();

            window.WantsKey = false;
            events.Enqueue(new GlkEvent(GlkEvent.Key, window.Id, key));
        }

        private GlkWindow FindKeyWindow(GlkWindow? window)
        {
            window ??= windows.Find(each => each.WantsKey);

            return window is { WantsKey: true } ? window : throw new InvalidOperationException("The game doesn't wait for a key.");
        }

        /// <summary>Forgets what was printed before the game waited, which has been seen now.</summary>
        private void StartTurn()
        {
            if (hasStartedTurn)
            {
                return;
            }

            hasStartedTurn = true;

            foreach (GlkWindow window in windows)
            {
                window.StartTurn();
            }
        }

        private void StartWaiting(Waiting reason)
        {
            waiting = reason;
            hasStartedTurn = false;
        }

        /// <summary>Puts a line in the game's memory, and ends the request for it.</summary>
        private GlkEvent FinishLine(GlkWindow window, string line, uint terminator)
        {
            GlkLineRequest request = window.LineRequest!;
            uint[] characters = GlkCase.ToNumbers(line);
            uint count = Math.Min((uint)characters.Length, request.MaxLength);

            for (uint i = 0; i < count; i++)
            {
                WriteCharacter(request.Address, i, characters[i], request.IsUni);
            }

            window.LineRequest = null;

            if (window.EchoesLines)
            {
                window.EchoLine(line);
            }

            return new GlkEvent(GlkEvent.Line, window.Id, count, terminator);
        }

        private void ArrangeWindows() => root?.Arrange(0, 0, ScreenWidth, ScreenHeight);

        /// <summary>Writes the files that the game changed.</summary>
        private void WriteFiles()
        {
            foreach (GlkStream stream in streams)
            {
                WriteFile(stream);
            }
        }

        private void WriteFile(GlkStream stream)
        {
            if (stream is GlkDataStream { IsChanged: true, FileName: string name } file)
            {
                Files.Write(name, file.Contents);
                file.IsChanged = false;
            }
        }

        private uint AddFileReference(string name, uint usage, uint rock)
        {
            GlkFileReference reference = GlkFileReference.Create(++lastId, rock, name, usage);

            fileReferences.Add(reference);

            return reference.Id;
        }
    }
}
