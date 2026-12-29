namespace GLR
{
    /// <summary>How a game's code is run.</summary>
    public enum ExecutionMode
    {
        /// <summary>
        /// Functions are interpreted at first, and those that are called often are compiled on another thread, for all machines of the
        /// game. Where .NET can't do that, everything is interpreted.
        /// </summary>
        Automatic,

        /// <summary>Nothing is compiled. Slower, but simpler: for tests.</summary>
        Interpret,

        /// <summary>Each function is compiled when it's first called, while the game waits. For tests.</summary>
        Compile,
    }

    /// <summary>
    /// A function of a game as .NET code. All machines of the game share it, on any thread.
    /// </summary>
    /// <remarks>
    /// The state of a game is always in its machine, and never only on .NET's stack: before a call, the code writes its local variables
    /// to the machine's stack. So when a game has to stop, for input or because it restored another state, all code that runs simply
    /// returns, and the machine goes on later at one of the entries.
    /// </remarks>
    internal class CompiledCode
    {
        private readonly Runner runner;

        public CompiledCode(System.Reflection.Emit.DynamicMethod method, uint localsSize, Instruction[] instructions, Function[] functions)
        {
            LocalsSize = localsSize;
            Instructions = instructions;
            Functions = functions;

            runner = method.CreateDelegate<Runner>(this);
        }

        private delegate bool Runner(GlulxMachine machine, int entry);

        /// <summary>The size of the locals that it was compiled for.</summary>
        public uint LocalsSize { get; }

        // what the code refers to
        public Instruction[] Instructions { get; }

        public Function[] Functions { get; }

        /// <summary>Has .NET make machine code of it now, by running it without doing anything.</summary>
        public void Prepare() => runner(null!, -1);

        /// <summary>Runs it, in the current frame of a machine.</summary>
        /// <param name="entry">Where to start: zero for the start of the function.</param>
        /// <returns>
        /// True if the function returned: the result is in <see cref="GlulxMachine.result"/>, and the frame is still there. False if the
        /// machine has to go on elsewhere, at its current instruction.
        /// </returns>
        public bool Run(GlulxMachine machine, int entry) => runner(machine, entry);
    }

    /// <summary>A place where compiled code can be entered.</summary>
    internal record CodeEntry(CompiledCode Code, int Index);
}
