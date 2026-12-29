namespace GLR
{
    /// <summary>
    /// Everything about a running game at some time: more than a saved game has, so that a machine that is set to it does exactly the
    /// same as the one it's from. It never changes, and can be used for any number of machines, also on different threads.
    /// </summary>
    /// <remarks>It shares the memory that didn't change with other states, so it's quick to make and doesn't take much space.</remarks>
    public partial class MachineState
    {
        internal MachineState(GlulxGame game, MachineData data)
        {
            Game = game;
            Data = data;
        }

        public GlulxGame Game { get; }

        internal MachineData Data { get; }
    }

    /// <summary>The contents of a <see cref="MachineState"/>.</summary>
    internal class MachineData
    {
        public required GameState State { get; init; }

        public required GameState[] UndoStates { get; init; }

        /// <summary>The address of the next instruction. Null if the game is over.</summary>
        public required uint? Address { get; init; }

        public required uint FramePointer { get; init; }

        public required IOSystem IOSystem { get; init; }

        public required uint IORock { get; init; }

        public required uint StringTable { get; init; }

        public required uint ProtectedStart { get; init; }

        public required uint ProtectedLength { get; init; }

        public required KeyValuePair<uint, uint>[] AcceleratedFunctions { get; init; }

        /// <summary>
        /// The same by the functions' numbers, which are others in each run of the program. Null if it's from an earlier one.
        /// </summary>
        public required byte[]? Accelerations { get; init; }

        public required uint[] AccelerationParameters { get; init; }

        public required GlulxRandom Random { get; init; }

        public required uint RandomSeed { get; init; }

        public required Operand? WaitingStore { get; init; }

        public required bool IsFinished { get; init; }

        public required long InstructionCount { get; init; }

        public required Glk Glk { get; init; }
    }

    /// <summary>
    /// What a saved game has. The program counter and the frame are in the call stub at the end of the stack, if it was made by the
    /// game itself.
    /// </summary>
    internal record GameState(MemoryState Memory, HeapState Heap, byte[] Stack);

    /// <summary>Where a game's output goes.</summary>
    internal enum IOSystem : uint
    {
        None = 0,

        /// <summary>To a function of the game, one character at a time.</summary>
        Filter = 1,

        Glk = 2,
    }
}
