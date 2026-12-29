namespace GLR
{
    internal enum OperandKind : byte
    {
        /// <summary>The value itself. For a store, it's thrown away.</summary>
        Constant,

        /// <summary>In memory, at an address.</summary>
        Memory,

        /// <summary>In a local variable, at an offset in bytes.</summary>
        Local,

        /// <summary>Popped off the stack, or pushed on it for a store.</summary>
        Stack,
    }

    internal readonly struct Operand
    {
        public Operand(OperandKind kind, uint value)
        {
            Kind = kind;
            Value = value;
        }

        public OperandKind Kind { get; }

        public uint Value { get; }
    }

    /// <summary>
    /// A decoded instruction. It leads to the ones that can come after it, which are looked up when they're first needed, so
    /// code that never runs is never decoded.
    /// </summary>
    /// <remarks>
    /// Instructions in ROM are shared by all machines of a game, on any thread. Everything that is filled in later has the same value
    /// whoever does it, so it doesn't matter if two do it at once.
    /// </remarks>
    internal class Instruction
    {
        private const int OpcodeTwoBytes = 0x8000;
        private const uint OpcodeFourBytes = 0xC0000000;

        private Instruction? next;
        private Instruction? target;
        private Function? callee;

        private Instruction(Opcode opcode, uint address, uint nextAddress, bool isFixed, Operand[] operands)
        {
            Opcode = opcode;
            Address = address;
            NextAddress = nextAddress;
            IsFixed = isFixed;
            Operands = operands;

            A = operands.Length > 0 ? operands[0] : default;
            B = operands.Length > 1 ? operands[1] : default;
            C = operands.Length > 2 ? operands[2] : default;
        }

        public Opcode Opcode { get; }

        public uint Address { get; }

        /// <summary>The address of the instruction after this one, which branches are counted from.</summary>
        public uint NextAddress { get; }

        /// <summary>Whether it's in ROM, and can't change.</summary>
        public bool IsFixed { get; }

        public Operand[] Operands { get; }

        /// <summary>The compiled code that can go on here, if there is any yet.</summary>
        public CodeEntry? Entry { get; set; }

        // the first ones, which are used most
        public Operand A { get; }

        public Operand B { get; }

        public Operand C { get; }

        /// <summary>The instruction after this one.</summary>
        public Instruction GetNext(GlulxGame game, GlulxMemory memory) => next ?? Find(ref next, NextAddress, game, memory);

        /// <summary>The instruction that a branch goes to, for a branch with a constant.</summary>
        public Instruction GetTarget(uint offset, GlulxGame game, GlulxMemory memory) =>
            target ?? Find(ref target, NextAddress + offset - 2, game, memory);

        /// <summary>The function that it calls, for a call with a constant address.</summary>
        public Function GetCallee(uint address, GlulxGame game, GlulxMemory memory)
        {
            if (callee != null)
            {
                return callee;
            }

            Function function = game.GetFunction(memory, address);

            if (IsFixed && function.CodeStart <= game.RamStart)
            {
                callee = function;
            }

            return function;
        }

        /// <summary>One that is never run, and only stands for something.</summary>
        public static Instruction CreateMarker() => new(Opcode.Nop, 0, 0, isFixed: false, []);

        public static Instruction Decode(GlulxMemory memory, uint address)
        {
            uint at = address;
            uint opcode = memory.ReadByte(at);

            if (opcode < 0x80)
            {
                at++;
            }
            else if (opcode < 0xC0)
            {
                opcode = (uint)(memory.ReadShort(at) - OpcodeTwoBytes);
                at += 2;
            }
            else
            {
                opcode = memory.ReadWord(at) - OpcodeFourBytes;
                at += 4;
            }

            string types = Opcodes.FindOperands(opcode) ?? throw new GlulxException($"Unknown instruction 0x{opcode:X}", address);

            uint modes = at;
            at += (uint)(types.Length + 1) / 2;

            Operand[] operands = types.Length == 0 ? [] : new Operand[types.Length];

            for (int i = 0; i < operands.Length; i++)
            {
                int pair = memory.ReadByte(modes + (uint)i / 2);
                int mode = i % 2 == 0 ? pair & 0x0F : pair >> 4;

                operands[i] = DecodeOperand(memory, ref at, mode, types[i] == 'S', address);
            }

            return new Instruction((Opcode)opcode, address, at, at <= memory.RamStart, operands);
        }

        private Instruction Find(ref Instruction? known, uint address, GlulxGame game, GlulxMemory memory)
        {
            Instruction found = game.GetInstruction(memory, address);

            if (IsFixed && found.IsFixed)
            {
                known = found;
            }

            return found;
        }

        private static Operand DecodeOperand(GlulxMemory memory, ref uint at, int mode, bool isStore, uint address)
        {
            if (isStore && mode is 1 or 2 or 3)
            {
                throw new GlulxException("Storing to a constant", address);
            }

            uint value;

            switch (mode)
            {
                case 0:
                case 8:
                    value = 0;
                    break;

                case 1:
                    value = (uint)(sbyte)memory.ReadByte(at);
                    at += 1;
                    break;

                case 2:
                    value = (uint)(short)memory.ReadShort(at);
                    at += 2;
                    break;

                case 5 or 9 or 0xD:
                    value = memory.ReadByte(at);
                    at += 1;
                    break;

                case 6 or 0xA or 0xE:
                    value = memory.ReadShort(at);
                    at += 2;
                    break;

                case 3 or 7 or 0xB or 0xF:
                    value = memory.ReadWord(at);
                    at += 4;
                    break;

                default:
                    throw new GlulxException($"Unknown kind of operand {mode}", address);
            }

            return mode switch
            {
                < 4 => new Operand(OperandKind.Constant, value),
                < 8 => new Operand(OperandKind.Memory, value),
                8 => new Operand(OperandKind.Stack, 0),
                < 0xC => new Operand(OperandKind.Local, value),
                _ => new Operand(OperandKind.Memory, value + memory.RamStart),
            };
        }
    }

    /// <summary>A function's header.</summary>
    internal class Function
    {
        private const byte StackArguments = 0xC0;
        private const byte LocalArguments = 0xC1;

        // Compiling takes much longer than interpreting it once. With 10, compiling Counterfeit Monkey takes twice as long as with 30, and it
        // is hardly faster for it
        private const int CallsBeforeCompiling = 30;

        // before the format of the locals: the length of the frame, and where the locals start
        private const int FrameHeaderSize = 8;

        private Instruction? first;
        private CompiledCode? code;
        private bool isCompiled;
        private int callCount;

        private Function(uint address, bool takesStackArguments, uint codeStart, byte[] frame, uint localsStart, (int Offset, int Size)[] locals)
        {
            Address = address;
            TakesStackArguments = takesStackArguments;
            CodeStart = codeStart;
            Frame = frame;
            LocalsStart = localsStart;
            Locals = locals;
        }

        public uint Address { get; }

        /// <summary>Whether it takes its arguments on the stack, and not in its locals.</summary>
        public bool TakesStackArguments { get; }

        /// <summary>A small number for each function in ROM. Zero for others, which can change.</summary>
        public int Id { get; set; }

        public uint CodeStart { get; }

        /// <summary>A new frame for it, as it's put on the stack: its header, and the locals as zeros.</summary>
        public byte[] Frame { get; }

        /// <summary>Where the locals start in the frame.</summary>
        public uint LocalsStart { get; }

        /// <summary>The place in the frame and the size in bytes of each local, for the arguments.</summary>
        public (int Offset, int Size)[] Locals { get; }

        public Instruction GetFirst(GlulxGame game, GlulxMemory memory)
        {
            if (first != null)
            {
                return first;
            }

            Instruction found = game.GetInstruction(memory, CodeStart);

            if (found.IsFixed)
            {
                first = found;
            }

            return found;
        }

        /// <summary>The function as .NET code. Null if it isn't compiled yet, or can only be interpreted.</summary>
        public CompiledCode? Code => code;

        /// <summary>To be called when it's called and isn't compiled. If that happens often, it's compiled on another thread.</summary>
        public void CountCall(GlulxGame game, GlulxMemory memory)
        {
            // Machines on several threads can miss some, which doesn't matter
            if (Id != 0 && callCount < CallsBeforeCompiling && ++callCount == CallsBeforeCompiling)
            {
                game.CompileLater(this, memory);
            }
        }

        /// <summary>Compiles it now, unless that was done or tried before.</summary>
        public void Compile(GlulxGame game, GlulxMemory memory)
        {
            if (Id == 0 || Volatile.Read(ref isCompiled))
            {
                return;
            }

            lock (this)
            {
                if (!isCompiled)
                {
                    code = game.Compile(this, memory);
                    Volatile.Write(ref isCompiled, true);
                }
            }
        }

        public static Function Decode(GlulxMemory memory, uint address)
        {
            byte type = memory.ReadByte(address);

            if (type is not (StackArguments or LocalArguments))
            {
                throw new GlulxException($"Calling something that isn't a function: 0x{address:X}.");
            }

            List<byte> format = [];
            List<(int Offset, int Size)> locals = [];

            uint at = address + 1;
            int offset = 0;

            while (true)
            {
                byte size = memory.ReadByte(at);
                byte count = memory.ReadByte(at + 1);

                at += 2;
                format.Add(size);
                format.Add(count);

                if (size == 0)
                {
                    break;
                }

                if (size is not (1 or 2 or 4))
                {
                    throw new GlulxException($"A function with a damaged header: 0x{address:X}.");
                }

                offset = Align(offset, size);

                for (int i = 0; i < count; i++)
                {
                    locals.Add((offset, size));
                    offset += size;
                }
            }

            int localsStart = Align(FrameHeaderSize + format.Count, 4);
            byte[] frame = new byte[localsStart + Align(offset, 4)];

            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame, frame.Length);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), localsStart);
            format.CopyTo(frame, FrameHeaderSize);

            var places = locals.Select(local => (local.Offset + localsStart, local.Size)).ToArray();

            return new Function(address, type == StackArguments, at, frame, (uint)localsStart, places);
        }

        private static int Align(int value, int size) => (value + size - 1) / size * size;
    }

    /// <summary>
    /// A node in the tree that compressed strings are decoded with. Like instructions, nodes are read when they're first needed.
    /// </summary>
    internal class StringNode
    {
        public const byte Branch = 0x00;
        public const byte End = 0x01;
        public const byte Character = 0x02;
        public const byte Characters = 0x03;
        public const byte UniCharacter = 0x04;
        public const byte UniCharacters = 0x05;
        public const byte Reference = 0x08;
        public const byte DoubleReference = 0x09;
        public const byte ReferenceWithArguments = 0x0A;
        public const byte DoubleReferenceWithArguments = 0x0B;

        private StringNode? left;
        private StringNode? right;

        private StringNode(byte type, uint content, uint value)
        {
            Type = type;
            Content = content;
            Value = value;
        }

        public byte Type { get; }

        /// <summary>The address of what follows the type.</summary>
        public uint Content { get; }

        /// <summary>The character, or the address that a reference is for.</summary>
        public uint Value { get; }

        public StringNode GetChild(GlulxMemory memory, int bit) => bit == 0
            ? left ??= Read(memory, memory.ReadWord(Content))
            : right ??= Read(memory, memory.ReadWord(Content + 4));

        public static StringNode Read(GlulxMemory memory, uint address)
        {
            byte type = memory.ReadByte(address);
            uint content = address + 1;

            uint value = type switch
            {
                Character => memory.ReadByte(content),
                UniCharacter or (>= Reference and <= DoubleReferenceWithArguments) => memory.ReadWord(content),
                Branch or End or Characters or UniCharacters => 0,
                _ => throw new GlulxException($"The table for compressed strings is damaged: type {type}."),
            };

            return new StringNode(type, content, value);
        }
    }
}
