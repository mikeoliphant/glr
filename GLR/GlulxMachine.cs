using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GLR
{
    /// <summary>Why a game stopped running for now.</summary>
    public enum StopReason
    {
        /// <summary>It waits for a line, a key or something else from the player: <see cref="GLR.Glk"/> says what.</summary>
        Input,

        /// <summary>It wants the player to choose a file: <see cref="Glk.FileRequest"/>.</summary>
        File,

        /// <summary>It's over.</summary>
        Finished,

        /// <summary>It ran as many instructions as it was allowed to.</summary>
        Limit,
    }

    /// <summary>
    /// A running game. <see cref="Run"/> returns whenever the game needs something from outside, which <see cref="Glk"/> is then
    /// given. A machine may be used by one thread at a time; others of the same <see cref="GlulxGame"/> can run in parallel.
    /// </summary>
    public partial class GlulxMachine
    {
        // the values of a call stub: where the result goes, the program counter and the frame
        private const int StubSize = 16;

        // how many instructions run between looking whether to stop
        private const int CheckInterval = 1 << 16;

        internal readonly GlulxMemory memory;
        private readonly GlulxHeap heap;
        private readonly GlulxRandom random = new();

        // used when the game asks for numbers that can't be predicted. Zero if they really shouldn't be
        private uint randomSeed;

        // Everything on it is big-endian, as in a saved game. The locals start at an offset in the current frame, and the values pushed
        // by the function after them.
        internal readonly byte[] stack;
        private uint stackPointer;
        private uint framePointer;
        internal uint localsStart;
        private uint valuesStart;

        private readonly ExecutionMode mode;

        private Instruction? current;

        // The instructions that made the calls that are still running, to get back to them quickly. Only a help: the stack is what
        // counts, and this can lack some.
        private Instruction[] callers = new Instruction[256];
        private int callerCount;

        internal uint[] arguments = new uint[16];
        private readonly uint[] values = new uint[8];

        // where the result of a Glk call goes that waits for something from outside
        private Operand? waitingStore;

        public GlulxMachine(GlulxGame game, ExecutionMode mode = ExecutionMode.Automatic)
        {
            Game = game;
            this.mode = RuntimeFeature.IsDynamicCodeCompiled ? mode : ExecutionMode.Interpret;
            memory = new GlulxMemory(game);
            heap = new GlulxHeap(memory);
            stack = new byte[game.StackSize];
            Glk = new Glk(this);

            Start();
        }

        public GlulxGame Game { get; }

        /// <summary>The game's windows, input and files.</summary>
        public Glk Glk { get; }

        /// <summary>How many instructions have run so far.</summary>
        public long InstructionCount { get; private set; }

        public bool IsFinished { get; private set; }

        /// <summary>The address of the next instruction.</summary>
        public uint ProgramCounter => current?.Address ?? 0;

        public uint MemorySize => memory.Size;

        internal GlulxMemory Memory => memory;

        /// <summary>The part of the stack that's in use.</summary>
        internal ReadOnlySpan<byte> UsedStack => stack.AsSpan(0, (int)stackPointer);

        /// <summary>Has the game get the same random numbers each time, for tests. Zero for ones that can't be predicted.</summary>
        /// <remarks>A game can still choose its own sequence. When it asks for unpredictable numbers, it gets these.</remarks>
        public void SeedRandom(uint seed)
        {
            randomSeed = seed;
            random.Seed(seed);
        }

        public byte ReadByte(uint address) => memory.ReadByte(address);

        public ushort ReadShort(uint address) => memory.ReadShort(address);

        public uint ReadWord(uint address) => memory.ReadWord(address);

        /// <summary>Runs the game until it needs something, or is over.</summary>
        /// <param name="maxInstructions">
        /// After this many instructions, it returns too, and can be called again to go on. Compiled code runs a few more, up to the next
        /// call or the end of a loop.
        /// </param>
        /// <exception cref="GlulxException">The game did something wrong. It can't go on.</exception>
        public StopReason Run(long maxInstructions = long.MaxValue, CancellationToken cancellation = default)
        {
            if (IsFinished)
            {
                return StopReason.Finished;
            }

            if (waitingStore is Operand store)
            {
                if (!Glk.TryFinishWaiting(out uint result))
                {
                    return Glk.WaitReason;
                }

                waitingStore = null;
                Store(store, result);
            }

            long remaining = maxInstructions;

            while (remaining > 0)
            {
                cancellation.ThrowIfCancellationRequested();

                int count = (int)Math.Min(remaining, CheckInterval);
                int left = mode == ExecutionMode.Interpret ? Interpret(count) : RunCompiled(count);

                InstructionCount += count - left;
                remaining -= count - left;

                if (IsFinished)
                {
                    Glk.Finish();

                    return StopReason.Finished;
                }

                if (waitingStore != null)
                {
                    return Glk.WaitReason;
                }
            }

            return StopReason.Limit;
        }

        internal void Finish() => IsFinished = true;

        private void Start()
        {
            stackPointer = 0;
            framePointer = 0;
            callerCount = 0;
            tracedCalls.Clear();
            ioSystem = IOSystem.None;
            ioRock = 0;
            stringTable = Game.StringTable;

            current = Enter(Game.StartFunction, 0);
        }

        private Instruction FindInstruction(uint address) => Game.GetInstruction(memory, address);

        // ---- the stack ----

        // only for places in the stack that were checked: these don't
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private uint ReadStack(uint at) => BinaryPrimitives.ReverseEndianness(
            Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(stack), at)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteStack(uint at, uint value) => Unsafe.WriteUnaligned(
            ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(stack), at), BinaryPrimitives.ReverseEndianness(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Push(uint value)
        {
            if (stackPointer > stack.Length - 4)
            {
                ThrowStackOverflow();
            }

            WriteStack(stackPointer, value);
            stackPointer += 4;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal uint Pop()
        {
            if (stackPointer < valuesStart + 4)
            {
                ThrowStackUnderflow();
            }

            stackPointer -= 4;

            return ReadStack(stackPointer);
        }

        private static void ThrowStackOverflow() => throw new GlulxException("The stack is full.");

        private static void ThrowStackUnderflow() => throw new GlulxException("Taking more from the stack than there is.");

        /// <summary>The number of values on the stack that belong to the current function.</summary>
        private uint StackCount => (stackPointer - valuesStart) / 4;

        private void CheckStackCount(uint count)
        {
            if (count > StackCount)
            {
                ThrowStackUnderflow();
            }
        }

        /// <summary>The address on the stack of a local variable.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private uint LocalAt(uint offset, uint size)
        {
            uint available = valuesStart - localsStart;

            if (offset >= available || available - offset < size)
            {
                ThrowNoLocal(offset);
            }

            return localsStart + offset;
        }

        private static void ThrowNoLocal(uint offset) => throw new GlulxException($"There's no local variable at {offset}.");

        internal void PopArguments(uint count)
        {
            CheckStackCount(count);

            if (arguments.Length < count)
            {
                arguments = new uint[count];
            }

            for (uint i = 0; i < count; i++)
            {
                stackPointer -= 4;
                arguments[i] = ReadStack(stackPointer);
            }
        }

        private void RollStack(uint count, int places)
        {
            CheckStackCount(count);

            if (count == 0)
            {
                return;
            }

            int up = (int)(((long)places % count + count) % count);

            if (up == 0)
            {
                return;
            }

            Span<byte> rolled = stack.AsSpan((int)(stackPointer - 4 * count), (int)(4 * count));
            byte[] before = rolled.ToArray();

            before.AsSpan(0, before.Length - 4 * up).CopyTo(rolled[(4 * up)..]);
            before.AsSpan(before.Length - 4 * up).CopyTo(rolled);
        }

        // ---- operands ----

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private uint Load(Operand operand) => operand.Kind switch
        {
            OperandKind.Constant => operand.Value,
            OperandKind.Local => ReadStack(LocalAt(operand.Value, 4)),
            OperandKind.Memory => memory.ReadWord(operand.Value),
            _ => Pop(),
        };

        private void LoadValues(Instruction instruction, int count)
        {
            for (int i = 0; i < count; i++)
            {
                values[i] = Load(instruction.Operands[i]);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Store(Operand operand, uint value)
        {
            switch (operand.Kind)
            {
                case OperandKind.Local:
                    WriteStack(LocalAt(operand.Value, 4), value);
                    break;

                case OperandKind.Stack:
                    Push(value);
                    break;

                case OperandKind.Memory:
                    memory.WriteWord(operand.Value, value);
                    break;
            }
        }

        private void CopyShort(Operand from, Operand to)
        {
            uint value = from.Kind switch
            {
                OperandKind.Local => BinaryPrimitives.ReadUInt16BigEndian(stack.AsSpan((int)LocalAt(from.Value, 2))),
                OperandKind.Memory => memory.ReadShort(from.Value),
                _ => (ushort)Load(from),
            };

            switch (to.Kind)
            {
                case OperandKind.Local:
                    BinaryPrimitives.WriteUInt16BigEndian(stack.AsSpan((int)LocalAt(to.Value, 2)), (ushort)value);
                    break;

                case OperandKind.Memory:
                    memory.WriteShort(to.Value, (ushort)value);
                    break;

                default:
                    Store(to, value);
                    break;
            }
        }

        private void CopyByte(Operand from, Operand to)
        {
            uint value = from.Kind switch
            {
                OperandKind.Local => stack[LocalAt(from.Value, 1)],
                OperandKind.Memory => memory.ReadByte(from.Value),
                _ => (byte)Load(from),
            };

            switch (to.Kind)
            {
                case OperandKind.Local:
                    stack[LocalAt(to.Value, 1)] = (byte)value;
                    break;

                case OperandKind.Memory:
                    memory.WriteByte(to.Value, (byte)value);
                    break;

                default:
                    Store(to, value);
                    break;
            }
        }

        // ---- calls ----

        // The kinds of call stubs beyond those that say where a result goes, which are the same as those of operands
        private const uint ResumeCompressedString = 0x10;
        private const uint ResumeAfterString = 0x11;
        private const uint ResumeNumber = 0x12;
        private const uint ResumeString = 0x13;
        private const uint ResumeUniString = 0x14;

        private void PushStub(uint kind, uint value, uint programCounter)
        {
            if (stackPointer > stack.Length - StubSize)
            {
                ThrowStackOverflow();
            }

            WriteStack(stackPointer, kind);
            WriteStack(stackPointer + 4, value);
            WriteStack(stackPointer + 8, programCounter);
            WriteStack(stackPointer + 12, framePointer);

            stackPointer += StubSize;
        }

        private void PushStub(Operand store, Instruction caller)
        {
            PushStub((uint)store.Kind, store.Value, caller.NextAddress);
            PushCaller(caller);
        }

        private void PushCaller(Instruction caller)
        {
            if (callerCount == callers.Length)
            {
                Array.Resize(ref callers, 2 * callers.Length);
            }

            callers[callerCount++] = caller;
        }

        /// <summary>The instruction to go on with after a call.</summary>
        private Instruction PopCaller(uint programCounter)
        {
            if (callerCount > 0)
            {
                Instruction caller = callers[--callerCount];

                if (caller.NextAddress == programCounter)
                {
                    return caller.GetNext(Game, memory);
                }

                // Something else than a return, such as a restored game, changed the stack
                callerCount = 0;
            }

            return FindInstruction(programCounter);
        }

        private static void ThrowDamagedStack() => throw new GlulxException("The stack is damaged.");

        private void SetFrame(uint pointer)
        {
            framePointer = pointer;
            if (pointer > stackPointer || stackPointer - pointer < 8)
            {
                ThrowDamagedStack();
            }

            localsStart = pointer + ReadStack(pointer + 4);
            valuesStart = pointer + ReadStack(pointer);

            if (localsStart < pointer || localsStart > valuesStart || valuesStart > stackPointer)
            {
                ThrowDamagedStack();
            }
        }

        /// <summary>Goes on where the last call stub says, with the result of the call.</summary>
        /// <returns>The next instruction.</returns>
        private Instruction? PopStub(uint result)
        {
            if (stackPointer < StubSize)
            {
                ThrowStackUnderflow();
            }

            stackPointer -= StubSize;

            uint kind = ReadStack(stackPointer);
            uint value = ReadStack(stackPointer + 4);
            uint programCounter = ReadStack(stackPointer + 8);

            SetFrame(ReadStack(stackPointer + 12));

            switch (kind)
            {
                case <= (uint)OperandKind.Stack:
                    Store(new Operand((OperandKind)kind, value), result);

                    return PopCaller(programCounter);

                case ResumeCompressedString:
                    return PrintString(programCounter, StringKind.Compressed, (int)value, null);

                case ResumeNumber:
                    return PrintNumber((int)programCounter, (int)value, null);

                case ResumeString:
                    return PrintString(programCounter, StringKind.Plain, 0, null);

                case ResumeUniString:
                    return PrintString(programCounter, StringKind.Uni, 0, null);

                default:
                    throw new GlulxException($"The stack is damaged: a call of kind {kind:X}.");
            }
        }

        /// <summary>Starts a function with the first of <see cref="arguments"/>. The call stub is on the stack already.</summary>
        /// <returns>Its first instruction.</returns>
        private Instruction Enter(Function function, uint count)
        {
            PrepareCode(function);

            MakeFrame(function, count);

            return function.GetFirst(Game, memory);
        }

        /// <summary>Puts the frame of a function on the stack, with the first of <see cref="arguments"/>.</summary>
        private void MakeFrame(Function function, uint count)
        {
            byte[] frame = function.Frame;

            if ((long)stackPointer + frame.Length + (function.TakesStackArguments ? 4L * count + 4 : 0) > stack.Length)
            {
                ThrowStackOverflow();
            }

            frame.CopyTo(stack.AsSpan((int)stackPointer));

            framePointer = stackPointer;
            localsStart = framePointer + function.LocalsStart;
            stackPointer += (uint)frame.Length;
            valuesStart = stackPointer;

            if (tracesCalls)
            {
                TraceCall(function.Address);
            }

            if (function.TakesStackArguments)
            {
                for (int i = (int)count - 1; i >= 0; i--)
                {
                    Push(arguments[i]);
                }

                Push(count);
            }
            else
            {
                (int Offset, int Size)[] locals = function.Locals;

                for (int i = 0; i < count && i < locals.Length; i++)
                {
                    uint at = framePointer + (uint)locals[i].Offset;

                    switch (locals[i].Size)
                    {
                        case 4:
                            WriteStack(at, arguments[i]);
                            break;

                        case 2:
                            BinaryPrimitives.WriteUInt16BigEndian(stack.AsSpan((int)at), (ushort)arguments[i]);
                            break;

                        default:
                            stack[at] = (byte)arguments[i];
                            break;
                    }
                }
            }
        }

        private Instruction Enter(uint address, uint count) => Enter(Game.GetFunction(memory, address), count);

        /// <summary>Calls a function with the first of <see cref="arguments"/>, for an instruction.</summary>
        /// <returns>The next instruction.</returns>
        private Instruction Call(Instruction caller, uint address, uint count, Operand store)
        {
            if (TryAccelerate(address, count, out uint result))
            {
                Store(store, result);

                return caller.GetNext(Game, memory);
            }

            Function function = caller.A.Kind == OperandKind.Constant
                ? caller.GetCallee(address, Game, memory)
                : Game.GetFunction(memory, address);

            PushStub(store, caller);

            return Enter(function, count);
        }

        /// <summary>Calls a function whose call stub is on the stack already, as when something is printed.</summary>
        private Instruction? CallAfterStub(uint address, uint count) =>
            TryAccelerate(address, count, out uint result) ? PopStub(result) : Enter(address, count);

        private Instruction? Return(uint result)
        {
            if (framePointer == returnFrame)
            {
                this.result = result;

                return Returned;
            }

            stackPointer = framePointer;

            if (stackPointer == 0)
            {
                Finish();

                return null;
            }

            return PopStub(result);
        }

        private Instruction? Branch(Instruction instruction, Operand operand, uint offset)
        {
            if (offset <= 1)
            {
                return Return(offset);
            }

            return operand.Kind == OperandKind.Constant
                ? instruction.GetTarget(offset, Game, memory)
                : FindInstruction(instruction.NextAddress + offset - 2);
        }
    }
}
