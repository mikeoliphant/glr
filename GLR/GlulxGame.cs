using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace GLR
{
    /// <summary>
    /// A loaded story. It never changes, and has all that running copies of the game (<see cref="GlulxMachine"/>) can share, on any
    /// thread: the story itself and its decoded code.
    /// </summary>
    public class GlulxGame
    {
        private const int HeaderSize = 36;

        // Files for 3.1.x and older, and for 2.0, which only lacks Unicode
        private const uint MinVersion = 0x00020000;
        private const uint MaxVersion = 0x000301FF;

        private readonly ConcurrentDictionary<uint, Instruction> instructions = new();
        private readonly ConcurrentDictionary<uint, Function> functions = new();
        private readonly ConcurrentDictionary<uint, StringNode> stringTables = new();
        private readonly Dictionary<uint, DataResource> resources;

        private int functionCount;

        // functions to compile on another thread. The memory is only used to read ROM
        private readonly ConcurrentQueue<(Function Function, GlulxMemory Memory)> waitingFunctions = new();
        private int isCompiling;

        private GlulxGame(byte[] image, Dictionary<uint, DataResource> resources)
        {
            this.resources = resources;

            uint Field(int offset) => BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(offset));

            if (image.Length < HeaderSize || !image.AsSpan().StartsWith("Glul"u8))
            {
                throw new GlulxException("This isn't a Glulx game.");
            }

            Version = Field(4);

            if (Version is < MinVersion or > MaxVersion)
            {
                throw new GlulxException($"This game needs version {Version >> 16}.{(Version >> 8) & 0xFF}.{Version & 0xFF} of Glulx.");
            }

            RamStart = Field(8);
            FileEnd = Field(12);
            MemoryEnd = Field(16);
            StackSize = Field(20);
            StartFunction = Field(24);
            StringTable = Field(28);

            bool isAligned = ((RamStart | FileEnd | MemoryEnd | StackSize) & 0xFF) == 0;

            if (!isAligned || RamStart < 0x100 || FileEnd < RamStart || MemoryEnd < FileEnd || FileEnd > image.Length ||
                MemoryEnd > GlulxMemory.MaxSize || StackSize > GlulxMemory.MaxSize)
            {
                throw new GlulxException("This game's file is damaged.");
            }

            Image = image.AsSpan(0, (int)FileEnd).ToArray();
            Pages = GlulxMemory.MakePages(Image, MemoryEnd);
        }

        /// <summary>The version of Glulx it was made for, such as 0x00030102 for 3.1.2.</summary>
        public uint Version { get; }

        /// <summary>Where the memory that can change starts.</summary>
        public uint RamStart { get; }

        /// <summary>The size of the story. The memory after it starts as zeros.</summary>
        public uint FileEnd { get; }

        /// <summary>The size of memory at the start.</summary>
        public uint MemoryEnd { get; }

        public uint StackSize { get; }

        public uint StartFunction { get; }

        public uint StringTable { get; }

        /// <summary>The story as it's in the file.</summary>
        internal byte[] Image { get; }

        /// <summary>The memory at the start, in pages.</summary>
        internal byte[][] Pages { get; }

        /// <summary>Loads a story file (.ulx), or a Blorb with one (.gblorb).</summary>
        public static GlulxGame Load(string path) => Load(File.ReadAllBytes(path));

        /// <summary>Loads the contents of a story file (.ulx), or of a Blorb with one (.gblorb).</summary>
        public static GlulxGame Load(byte[] file)
        {
            if (Blorb.IsBlorb(file))
            {
                Blorb blorb = Blorb.Read(file);

                return new GlulxGame(blorb.Story, blorb.Resources);
            }

            return new GlulxGame(file, []);
        }

        /// <summary>Whether the story's checksum is right.</summary>
        internal bool Verify()
        {
            const int ChecksumOffset = 32;

            uint sum = 0;

            for (int at = 0; at < Image.Length; at += 4)
            {
                if (at != ChecksumOffset)
                {
                    sum += BinaryPrimitives.ReadUInt32BigEndian(Image.AsSpan(at));
                }
            }

            return sum == BinaryPrimitives.ReadUInt32BigEndian(Image.AsSpan(ChecksumOffset));
        }

        internal DataResource? FindResource(uint number) => resources.GetValueOrDefault(number);

        /// <summary>
        /// The instruction at an address. Only those in ROM are kept: in RAM, code can change at any time.
        /// </summary>
        internal Instruction GetInstruction(GlulxMemory memory, uint address)
        {
            if (address >= RamStart)
            {
                return Instruction.Decode(memory, address);
            }

            if (instructions.TryGetValue(address, out Instruction? known))
            {
                return known;
            }

            Instruction instruction = Instruction.Decode(memory, address);

            return instruction.IsFixed ? instructions.GetOrAdd(address, instruction) : instruction;
        }

        /// <summary>The function at an address, kept if it's in ROM.</summary>
        internal Function GetFunction(GlulxMemory memory, uint address)
        {
            if (functions.TryGetValue(address, out Function? known))
            {
                return known;
            }

            Function function = Function.Decode(memory, address);

            if (function.CodeStart > RamStart)
            {
                return function;
            }

            function.Id = Interlocked.Increment(ref functionCount);

            return functions.GetOrAdd(address, function);
        }

        /// <summary>Compiles a function. Null if that isn't possible.</summary>
        internal CompiledCode? Compile(Function function, GlulxMemory memory)
        {
            if (Compiler.Compile(this, memory, function) is not (CompiledCode code, uint[] addresses))
            {
                return null;
            }

            // .NET only makes machine code of it when it first runs
            code.Prepare();

            SetEntry(function.CodeStart, new CodeEntry(code, 0));

            for (int i = 0; i < addresses.Length; i++)
            {
                SetEntry(addresses[i], new CodeEntry(code, i + 1));
            }

            return code;
        }

        /// <summary>Has a function compiled on another thread.</summary>
        internal void CompileLater(Function function, GlulxMemory memory)
        {
            waitingFunctions.Enqueue((function, memory));

            if (Interlocked.Exchange(ref isCompiling, 1) == 0)
            {
                Task.Run(CompileWaiting);
            }
        }

        private void CompileWaiting()
        {
            do
            {
                while (waitingFunctions.TryDequeue(out (Function Function, GlulxMemory Memory) waiting))
                {
                    try
                    {
                        waiting.Function.Compile(this, waiting.Memory);
                    }
                    catch (Exception exception)
                    {
                        // It just stays interpreted. ExecutionMode.Compile shows errors in the compiler
                        System.Diagnostics.Debug.Fail(exception.ToString());
                    }
                }

                Volatile.Write(ref isCompiling, 0);
            }
            while (!waitingFunctions.IsEmpty && Interlocked.Exchange(ref isCompiling, 1) == 0);
        }

        private void SetEntry(uint address, CodeEntry entry)
        {
            // Not if something there can't be decoded, or can change
            if (address < RamStart && instructions.TryGetValue(address, out Instruction? instruction))
            {
                instruction.Entry ??= entry;
            }
        }

        /// <summary>The root of the tree for compressed strings at an address, kept if it's in ROM.</summary>
        internal StringNode GetStringRoot(GlulxMemory memory, uint table)
        {
            if (stringTables.TryGetValue(table, out StringNode? known))
            {
                return known;
            }

            const uint RootOffset = 8;

            StringNode root = StringNode.Read(memory, memory.ReadWord(table + RootOffset));
            bool isFixed = (ulong)table + memory.ReadWord(table) <= RamStart;

            return isFixed ? stringTables.GetOrAdd(table, root) : root;
        }
    }
}
