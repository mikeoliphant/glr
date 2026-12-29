using System.Buffers.Binary;

namespace GLR
{
    public partial class GlulxMachine
    {
        // More is hardly any use, and each one holds what changed since the one before
        private const int MaxUndo = 100;

        // of the story, which a saved game starts with to know its own
        private const int IdentifierSize = 128;

        private readonly List<GameState> undoStates = [];

        // a part of memory that stays as it is whatever is restored
        private uint protectedStart;
        private uint protectedLength;

        /// <summary>How often the game has gone back to a saved game in this machine. Undo doesn't count.</summary>
        public int RestoreCount { get; private set; }

        /// <summary>How often the game has started over in this machine.</summary>
        public int RestartCount { get; private set; }

        /// <summary>
        /// The state of the game, from which it can go on later, in this machine or in others of the same <see cref="GlulxGame"/>. Not
        /// to be called while it runs.
        /// </summary>
        public MachineState Capture()
        {
            GlulxRandom randomCopy = new();

            randomCopy.CopyFrom(random);

            return new MachineState(Game, new MachineData
            {
                State = CaptureGame(),
                UndoStates = undoStates.ToArray(),
                Address = current?.Address,
                FramePointer = framePointer,
                IOSystem = ioSystem,
                IORock = ioRock,
                StringTable = stringTable,
                ProtectedStart = protectedStart,
                ProtectedLength = protectedLength,
                AcceleratedFunctions = acceleratedFunctions.ToArray(),
                Accelerations = (byte[])accelerations.Clone(),
                AccelerationParameters = (uint[])accelerationParameters.Clone(),
                Random = randomCopy,
                RandomSeed = randomSeed,
                WaitingStore = waitingStore,
                IsFinished = IsFinished,
                InstructionCount = InstructionCount,
                Glk = Glk.Capture(),
            });
        }

        /// <summary>
        /// Sets the game to a state from this machine or another one. This also works after an error. <see cref="Glk.Files"/> stays as
        /// it is, and the windows are new objects, with the same numbers as before.
        /// </summary>
        public void Restore(MachineState machineState)
        {
            if (machineState.Game != Game)
            {
                throw new ArgumentException("This is a state of another game.", nameof(machineState));
            }

            MachineData state = machineState.Data;

            // Nothing is protected from this
            memory.Restore(state.State.Memory);
            heap.Restore(state.State.Heap);
            state.State.Stack.CopyTo(stack, 0);

            stackPointer = (uint)state.State.Stack.Length;
            callerCount = 0;
            tracedCalls.Clear();
            returnFrame = NoFrame;

            undoStates.Clear();
            undoStates.AddRange(state.UndoStates);

            ioSystem = state.IOSystem;
            ioRock = state.IORock;
            stringTable = state.StringTable;
            protectedStart = state.ProtectedStart;
            protectedLength = state.ProtectedLength;

            RestoreAccelerations(state);
            state.AccelerationParameters.CopyTo(accelerationParameters, 0);

            random.CopyFrom(state.Random);
            randomSeed = state.RandomSeed;

            waitingStore = state.WaitingStore;
            IsFinished = state.IsFinished;
            InstructionCount = state.InstructionCount;
            Glk.CopyFrom(state.Glk);

            if (state.Address is uint address)
            {
                SetFrame(state.FramePointer);
                current = FindInstruction(address);
            }
            else
            {
                current = null;
            }
        }

        private void RestoreAccelerations(MachineData state)
        {
            acceleratedFunctions.Clear();
            accelerations = (byte[]?)state.Accelerations?.Clone() ?? [];

            foreach ((uint function, uint number) in state.AcceleratedFunctions)
            {
                if (state.Accelerations != null)
                {
                    acceleratedFunctions.Add(function, number);
                }
                else
                {
                    SetAcceleration(function, number);
                }
            }
        }

        private GameState CaptureGame() => new(memory.Capture(), heap.Capture(), UsedStack.ToArray());

        private void SaveUndo()
        {
            if (undoStates.Count == MaxUndo)
            {
                undoStates.RemoveAt(0);
            }

            undoStates.Add(CaptureGame());
        }

        private bool RestoreUndo()
        {
            if (undoStates.Count == 0)
            {
                return false;
            }

            GameState state = undoStates[^1];

            undoStates.RemoveAt(undoStates.Count - 1);
            Restore(state);

            return true;
        }

        private void Restore(GameState state)
        {
            isReplaced = true;

            byte[] kept = KeepProtected();

            memory.Restore(state.Memory);
            heap.Restore(state.Heap);
            state.Stack.CopyTo(stack, 0);

            stackPointer = (uint)state.Stack.Length;
            callerCount = 0;
            tracedCalls.Clear();

            PutBackProtected(kept);
        }

        private void Restart()
        {
            isReplaced = true;

            byte[] kept = KeepProtected();

            heap.Clear();
            memory.Restore(Game.MemoryEnd, Game.Pages);

            PutBackProtected(kept);
            Start();
            RestartCount++;
        }

        private byte[] KeepProtected()
        {
            ulong end = Math.Min((ulong)protectedStart + protectedLength, memory.Size);

            return protectedStart < end ? memory.Read(protectedStart, (uint)(end - protectedStart)).ToArray() : [];
        }

        private void PutBackProtected(byte[] kept)
        {
            // Part of it can be in ROM, or after the end of memory now
            uint start = Math.Max(protectedStart, Game.RamStart);
            uint end = (uint)Math.Min((ulong)protectedStart + protectedLength, memory.Size);

            if (start >= end)
            {
                return;
            }

            // What wasn't there before is new memory for the game, and so zero
            uint keptEnd = Math.Clamp(protectedStart + (uint)kept.Length, start, end);

            memory.Write(start, kept.AsSpan((int)(start - protectedStart))[..(int)(keptEnd - start)]);
            memory.Clear(keptEnd, end - keptEnd);
        }

        // ---- files: Quetzal, with the changes that the Glulx specification makes ----

        private bool Save(uint stream)
        {
            if (Glk.FindStream(stream) is not GlkStream target)
            {
                return false;
            }

            using MemoryStream body = new();

            body.Write("IFZS"u8);
            WriteChunk(body, "IFhd"u8, memory.Read(0, IdentifierSize));
            WriteChunk(body, "CMem"u8, CompressMemory());
            WriteChunk(body, "MAll"u8, PackHeap());
            WriteChunk(body, "Stks"u8, stack.AsSpan(0, (int)stackPointer));

            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(size, (uint)body.Length);

            target.WriteBytes("FORM"u8);
            target.WriteBytes(size);
            target.WriteBytes(body.ToArray());

            return true;
        }

        private static void WriteChunk(MemoryStream target, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(size, (uint)data.Length);

            target.Write(type);
            target.Write(size);
            target.Write(data);

            // The next one starts at an even position
            if (data.Length % 2 != 0)
            {
                target.WriteByte(0);
            }
        }

        /// <summary>The size of memory, and RAM as its difference from the story, with each run of zeros as a zero and its length less one.</summary>
        private byte[] CompressMemory()
        {
            using MemoryStream packed = new();

            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(size, memory.Size);
            packed.Write(size);

            ReadOnlySpan<byte> bytes = memory.Read(0, memory.Size);
            byte[] image = Game.Image;
            int zeros = 0;

            for (int at = (int)Game.RamStart; at < bytes.Length; at++)
            {
                byte difference = at < image.Length ? (byte)(bytes[at] ^ image[at]) : bytes[at];

                if (difference == 0)
                {
                    zeros++;

                    continue;
                }

                for (; zeros > 0; zeros -= Math.Min(zeros, 256))
                {
                    packed.WriteByte(0);
                    packed.WriteByte((byte)(Math.Min(zeros, 256) - 1));
                }

                packed.WriteByte(difference);
            }

            // The zeros at the end are left out
            return packed.ToArray();
        }

        private byte[] PackHeap()
        {
            HeapState state = heap.Capture();

            if (state.Start == 0)
            {
                return [];
            }

            byte[] packed = new byte[8 + 8 * state.Blocks.Length];

            BinaryPrimitives.WriteUInt32BigEndian(packed, state.Start);
            BinaryPrimitives.WriteInt32BigEndian(packed.AsSpan(4), state.Blocks.Length);

            for (int i = 0; i < state.Blocks.Length; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(packed.AsSpan(8 + 8 * i), state.Blocks[i].Address);
                BinaryPrimitives.WriteUInt32BigEndian(packed.AsSpan(12 + 8 * i), state.Blocks[i].Length);
            }

            return packed;
        }

        private bool Restore(uint stream)
        {
            if (Glk.FindStream(stream) is not GlkStream source || ReadSavedGame(source.ReadBytes()) is not GameState state)
            {
                return false;
            }

            Restore(state);
            RestoreCount++;

            return true;
        }

        /// <summary>Reads a saved game. Null if it's damaged, or for another story: then the game goes on as it was.</summary>
        private GameState? ReadSavedGame(ReadOnlySpan<byte> file)
        {
            const int HeaderSize = 12;

            if (file.Length < HeaderSize || !file.StartsWith("FORM"u8) || !file[8..].StartsWith("IFZS"u8))
            {
                return null;
            }

            ReadOnlySpan<byte> rest = file[HeaderSize..];
            bool isForThisStory = false;
            MemoryState? savedMemory = null;
            HeapState savedHeap = new(0, []);
            byte[]? savedStack = null;

            while (rest.Length >= 8)
            {
                ReadOnlySpan<byte> type = rest[..4];
                uint size = BinaryPrimitives.ReadUInt32BigEndian(rest[4..]);

                if (size > rest.Length - 8)
                {
                    return null;
                }

                ReadOnlySpan<byte> data = rest.Slice(8, (int)size);

                if (type.SequenceEqual("IFhd"u8))
                {
                    isForThisStory = data.SequenceEqual(Game.Image.AsSpan(0, IdentifierSize));
                }
                else if (type.SequenceEqual("CMem"u8) || type.SequenceEqual("UMem"u8))
                {
                    savedMemory = UnpackMemory(data, type[0] == 'C');

                    if (savedMemory == null)
                    {
                        return null;
                    }
                }
                else if (type.SequenceEqual("MAll"u8))
                {
                    savedHeap = UnpackHeap(data);
                }
                else if (type.SequenceEqual("Stks"u8))
                {
                    savedStack = data.ToArray();
                }

                rest = rest[Math.Min(rest.Length, 8 + (int)size + (int)(size % 2))..];
            }

            bool isWhole = isForThisStory && savedMemory != null && savedStack != null && savedStack.Length >= StubSize &&
                savedStack.Length <= stack.Length && IsHeapValid(savedHeap, savedMemory.Size);

            return isWhole ? new GameState(savedMemory!, savedHeap, savedStack!) : null;
        }

        private static bool IsHeapValid(HeapState state, uint memorySize)
        {
            ulong end = state.Start;

            foreach ((uint address, uint length) in state.Blocks)
            {
                if (address < end)
                {
                    return false;
                }

                end = (ulong)address + length;
            }

            return end <= memorySize;
        }

        private MemoryState? UnpackMemory(ReadOnlySpan<byte> data, bool isCompressed)
        {
            if (data.Length < 4)
            {
                return null;
            }

            uint size = BinaryPrimitives.ReadUInt32BigEndian(data);

            if (size < Game.MemoryEnd || size > GlulxMemory.MaxSize || (size & 0xFF) != 0)
            {
                return null;
            }

            byte[] bytes = new byte[size];

            Game.Image.CopyTo(bytes, 0);

            data = data[4..];

            int at = (int)Game.RamStart;

            if (!isCompressed)
            {
                if (data.Length != bytes.Length - at)
                {
                    return null;
                }

                data.CopyTo(bytes.AsSpan(at));
            }

            for (int i = 0; isCompressed && i < data.Length; i++)
            {
                if (data[i] == 0)
                {
                    i++;

                    if (i == data.Length)
                    {
                        return null;
                    }

                    at += data[i] + 1;
                }
                else
                {
                    if (at >= bytes.Length)
                    {
                        return null;
                    }

                    bytes[at++] ^= data[i];
                }
            }

            byte[][] pages = GlulxMemory.MakePages(bytes, size);

            // Those that are as in the story don't have to be kept twice
            for (int page = 0; page < Game.Pages.Length; page++)
            {
                if (pages[page].AsSpan().SequenceEqual(Game.Pages[page]))
                {
                    pages[page] = Game.Pages[page];
                }
            }

            return new MemoryState(size, pages);
        }

        private static HeapState UnpackHeap(ReadOnlySpan<byte> data)
        {
            if (data.Length < 8)
            {
                return new HeapState(0, []);
            }

            uint start = BinaryPrimitives.ReadUInt32BigEndian(data);
            var blocks = new (uint Address, uint Length)[(data.Length - 8) / 8];

            for (int i = 0; i < blocks.Length; i++)
            {
                blocks[i] = (BinaryPrimitives.ReadUInt32BigEndian(data[(8 + 8 * i)..]), BinaryPrimitives.ReadUInt32BigEndian(data[(12 + 8 * i)..]));
            }

            return new HeapState(start, blocks.OrderBy(block => block.Address).ToArray());
        }
    }
}
