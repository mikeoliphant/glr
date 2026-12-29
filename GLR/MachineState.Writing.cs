using System.IO.Compression;

namespace GLR
{
    public partial class MachineState
    {
        // "GLR state", and the version of the format, which isn't meant for other programs
        private static ReadOnlySpan<byte> Signature => "GLRs"u8;

        private const int CurrentFormat = 1;

        // of the story, to know that it's the same
        private const int IdentifierSize = 128;

        /// <summary>
        /// The state as bytes, to go on in another run of the program: see <see cref="FromBytes"/>. Unlike a saved game, it can be made
        /// wherever the game waits, and has the windows too. It's only meant for this library.
        /// </summary>
        /// <param name="maxUndo">How many of the latest undo states are in it.</param>
        public byte[] ToBytes(int maxUndo = int.MaxValue)
        {
            using MemoryStream target = new();

            target.Write(Signature);
            target.WriteByte(CurrentFormat);
            target.Write(Game.Image.AsSpan(0, IdentifierSize));

            using (DeflateStream packed = new(target, CompressionLevel.Fastest, leaveOpen: true))
            using (BinaryWriter writer = new(packed))
            {
                Write(writer, maxUndo);
            }

            return target.ToArray();
        }

        /// <summary>Reads what <see cref="ToBytes"/> made.</summary>
        /// <exception cref="GlulxException">It's from another game or another version of this library, or damaged.</exception>
        public static MachineState FromBytes(GlulxGame game, byte[] bytes)
        {
            int start = Signature.Length + 1 + IdentifierSize;

            if (bytes.Length < start || !bytes.AsSpan().StartsWith(Signature) || bytes[Signature.Length] != CurrentFormat)
            {
                throw new GlulxException("This isn't a state that can be read.");
            }

            if (!bytes.AsSpan(Signature.Length + 1, IdentifierSize).SequenceEqual(game.Image.AsSpan(0, IdentifierSize)))
            {
                throw new GlulxException("This is a state of another game.");
            }

            try
            {
                using DeflateStream packed = new(new MemoryStream(bytes, start, bytes.Length - start), CompressionMode.Decompress);
                using BinaryReader reader = new(packed);

                return new MachineState(game, Read(reader, game));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException or KeyNotFoundException
                or IndexOutOfRangeException or OverflowException)
            {
                throw new GlulxException($"This state is damaged: {ex.Message}");
            }
        }

        private void Write(BinaryWriter writer, int maxUndo)
        {
            GameState[] states = [Data.State, .. Data.UndoStates.TakeLast(maxUndo)];

            WriteStates(writer, states);

            writer.WriteOptional(Data.Address);
            writer.Write(Data.FramePointer);
            writer.Write((uint)Data.IOSystem);
            writer.Write(Data.IORock);
            writer.Write(Data.StringTable);
            writer.Write(Data.ProtectedStart);
            writer.Write(Data.ProtectedLength);

            writer.WriteList(Data.AcceleratedFunctions, function =>
            {
                writer.Write(function.Key);
                writer.Write(function.Value);
            });

            writer.WriteList(Data.AccelerationParameters, writer.Write);
            writer.WriteList(Data.Random.State, writer.Write);
            writer.Write(Data.RandomSeed);

            writer.Write(Data.WaitingStore != null);

            if (Data.WaitingStore is Operand store)
            {
                writer.Write((int)store.Kind);
                writer.Write(store.Value);
            }

            writer.Write(Data.IsFinished);
            writer.Write(Data.InstructionCount);

            Data.Glk.Write(writer);
        }

        private static MachineData Read(BinaryReader reader, GlulxGame game)
        {
            GameState[] states = ReadStates(reader, game);

            // in the order in which they were written
            return new MachineData
            {
                State = states[0],
                UndoStates = states[1..],
                Address = reader.ReadOptional(),
                FramePointer = reader.ReadUInt32(),
                IOSystem = (IOSystem)reader.ReadUInt32(),
                IORock = reader.ReadUInt32(),
                StringTable = reader.ReadUInt32(),
                ProtectedStart = reader.ReadUInt32(),
                ProtectedLength = reader.ReadUInt32(),
                AcceleratedFunctions = reader.ReadList(() => KeyValuePair.Create(reader.ReadUInt32(), reader.ReadUInt32())),
                Accelerations = null,
                AccelerationParameters = reader.ReadList(reader.ReadUInt32),
                Random = new GlulxRandom { State = reader.ReadList(reader.ReadUInt32) },
                RandomSeed = reader.ReadUInt32(),
                WaitingStore = reader.ReadBoolean() ? new Operand((OperandKind)reader.ReadInt32(), reader.ReadUInt32()) : null,
                IsFinished = reader.ReadBoolean(),
                InstructionCount = reader.ReadInt64(),
                Glk = Glk.Read(reader),
            };
        }

        /// <summary>
        /// Writes each page of memory once, however many of the states have it, and only those that aren't as in the story.
        /// </summary>
        private void WriteStates(BinaryWriter writer, GameState[] states)
        {
            Dictionary<byte[], int> written = new(ReferenceEqualityComparer.Instance);
            List<byte[]> pages = [];
            List<(int Page, int Contents)[]> changes = [];

            foreach (GameState state in states)
            {
                List<(int Page, int Contents)> changed = [];

                for (int page = 0; page < state.Memory.Pages.Length; page++)
                {
                    byte[] contents = state.Memory.Pages[page];
                    byte[] original = OriginalPage(Game, page);

                    if (ReferenceEquals(contents, original) || contents.AsSpan().SequenceEqual(original))
                    {
                        continue;
                    }

                    if (!written.TryGetValue(contents, out int number))
                    {
                        number = pages.Count;
                        written.Add(contents, number);
                        pages.Add(contents);
                    }

                    changed.Add((page, number));
                }

                changes.Add([.. changed]);
            }

            writer.WriteList(pages, writer.Write);
            writer.Write(states.Length);

            for (int i = 0; i < states.Length; i++)
            {
                writer.Write(states[i].Memory.Size);

                writer.WriteList(changes[i], change =>
                {
                    writer.Write(change.Page);
                    writer.Write(change.Contents);
                });

                writer.Write(states[i].Heap.Start);

                writer.WriteList(states[i].Heap.Blocks, block =>
                {
                    writer.Write(block.Address);
                    writer.Write(block.Length);
                });

                writer.WriteBytes(states[i].Stack);
            }
        }

        private static GameState[] ReadStates(BinaryReader reader, GlulxGame game)
        {
            byte[][] changed = reader.ReadList(() => reader.ReadExactly(GlulxMemory.PageSize));

            return reader.ReadList(() =>
            {
                uint size = reader.ReadUInt32();

                if (size < game.MemoryEnd || size > GlulxMemory.MaxSize || (size & 0xFF) != 0)
                {
                    throw new FormatException("the size of its memory is wrong.");
                }

                byte[][] pages = new byte[GlulxMemory.PageCount(size)][];

                for (int page = 0; page < pages.Length; page++)
                {
                    pages[page] = OriginalPage(game, page);
                }

                foreach ((int page, int contents) in reader.ReadList(() => (reader.ReadInt32(), reader.ReadInt32())))
                {
                    pages[page] = changed[contents];
                }

                HeapState heap = new(reader.ReadUInt32(), reader.ReadList(() => (reader.ReadUInt32(), reader.ReadUInt32())));
                byte[] stack = reader.ReadBytes();

                if (stack.Length > game.StackSize)
                {
                    throw new FormatException("its stack is too large.");
                }

                return new GameState(new MemoryState(size, pages), heap, stack);
            });
        }

        private static byte[] OriginalPage(GlulxGame game, int page) =>
            page < game.Pages.Length ? game.Pages[page] : GlulxMemory.ZeroPage;
    }

    /// <summary>What states have, besides what .NET can read and write.</summary>
    internal static class StateFormat
    {
        // far more than there ever are of anything, so that a damaged file can't ask for all memory
        private const int MaxCount = 1 << 28;

        public static void WriteList<T>(this BinaryWriter writer, IReadOnlyCollection<T> items, Action<T> write)
        {
            writer.Write(items.Count);

            foreach (T item in items)
            {
                write(item);
            }
        }

        public static T[] ReadList<T>(this BinaryReader reader, Func<T> read)
        {
            int count = reader.ReadInt32();
            List<T> items = [];

            for (int i = 0; i < count; i++)
            {
                items.Add(read());
            }

            return items.ToArray();
        }

        public static void WriteBytes(this BinaryWriter writer, byte[] bytes)
        {
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        public static byte[] ReadBytes(this BinaryReader reader) => reader.ReadExactly(reader.ReadInt32());

        public static byte[] ReadExactly(this BinaryReader reader, int count)
        {
            if (count is < 0 or > MaxCount)
            {
                throw new FormatException("a length in it is wrong.");
            }

            byte[] bytes = reader.ReadBytes(count);

            return bytes.Length == count ? bytes : throw new EndOfStreamException();
        }

        public static void WriteOptional(this BinaryWriter writer, uint? value)
        {
            writer.Write(value != null);
            writer.Write(value ?? 0);
        }

        public static uint? ReadOptional(this BinaryReader reader)
        {
            bool isThere = reader.ReadBoolean();
            uint value = reader.ReadUInt32();

            return isThere ? value : null;
        }

        public static void WriteOptional(this BinaryWriter writer, string? text)
        {
            writer.Write(text != null);
            writer.Write(text ?? "");
        }

        public static string? ReadOptionalString(this BinaryReader reader)
        {
            bool isThere = reader.ReadBoolean();
            string text = reader.ReadString();

            return isThere ? text : null;
        }
    }
}
