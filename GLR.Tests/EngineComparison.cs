namespace GLR.Tests
{
    /// <summary>Plays a game in the interpreter and with compiled code at the same time, and compares everything after each input.</summary>
    internal class EngineComparison
    {
        private readonly GlulxMachine interpreted;
        private readonly GlulxMachine compiled;

        public GlulxMachine Compiled => compiled;

        public EngineComparison(GlulxGame game, ExecutionMode mode)
        {
            interpreted = new GlulxMachine(game, ExecutionMode.Interpret);
            compiled = new GlulxMachine(game, mode);

            interpreted.SeedRandom(1);
            compiled.SeedRandom(1);
        }

        public string Text { get; private set; } = "";

        /// <summary>Sends a line, a key or a file name, whatever the game waits for, and runs to the next input.</summary>
        /// <param name="limit">Has the compiled one stop after about as many instructions each time.</param>
        public StopReason Play(string? input, long limit = long.MaxValue)
        {
            StopReason expected = Play(interpreted, input, long.MaxValue);
            StopReason reason = Play(compiled, input, limit);

            Assert.Equal(expected, reason);

            Text = GetText(interpreted);

            AssertSame(interpreted, compiled);

            return reason;
        }

        /// <summary>Compares everything about two machines.</summary>
        public static void AssertSame(GlulxMachine expected, GlulxMachine actual)
        {
            Assert.Equal(GetText(expected), GetText(actual));
            Assert.Equal(expected.InstructionCount, actual.InstructionCount);
            Assert.Equal(expected.ProgramCounter, actual.ProgramCounter);
            Assert.Equal(expected.MemorySize, actual.MemorySize);

            AssertSame(expected.Memory.Read(0, expected.MemorySize), actual.Memory.Read(0, actual.MemorySize), "Memory");
            AssertSame(expected.UsedStack, actual.UsedStack, "The stack");

        }

        public static StopReason Play(GlulxMachine machine, string? input, long limit)
        {
            if (input != null)
            {
                Send(machine.Glk, input);
            }

            StopReason reason;

            do
            {
                reason = machine.Run(limit);
            }
            while (reason == StopReason.Limit);

            return reason;
        }

        private static void Send(Glk glk, string input)
        {
            if (glk.FileRequest != null)
            {
                glk.SendFile(input);
            }
            else if (glk.InputWindow is { WantsLine: true })
            {
                glk.SendLine(input);
            }
            else
            {
                glk.SendKey(GlkKey.Return);
            }
        }

        private static string GetText(GlulxMachine machine) =>
            string.Concat(machine.Glk.Windows.SelectMany(window => window.Text).Select(run => run.Text));

        private static void AssertSame(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string what)
        {
            int same = expected.CommonPrefixLength(actual);

            Assert.True(same == expected.Length && same == actual.Length, $"{what} is different at 0x{same:X}.");
        }
    }
}
