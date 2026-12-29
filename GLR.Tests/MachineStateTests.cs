namespace GLR.Tests
{
    public class MachineStateTests
    {
        private static readonly string[] Tests = ["undo", "heap", "nonrandom", "filter", "restore", "acceleration", "memsize", "random"];

        private readonly GlulxGame game = GlulxGame.Load(Path.Combine(AppContext.BaseDirectory, "Stories", "glulxercise.ulx"));

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void GoesOnAsIfNothingHappened(ExecutionMode mode)
        {
            GlulxMachine expected = Start(mode);
            GlulxMachine machine = Start(mode);

            foreach (string test in Tests)
            {
                MachineState state = machine.Capture();

                EngineComparison.Play(machine, "all", long.MaxValue);
                machine.Restore(state);
                EngineComparison.AssertSame(expected, machine);

                EngineComparison.Play(expected, test, long.MaxValue);
                EngineComparison.Play(machine, test, long.MaxValue);
                EngineComparison.AssertSame(expected, machine);
            }
        }

        [Fact]
        public void CopiesOfOneStateRunInParallel()
        {
            GlulxMachine original = Start(ExecutionMode.Automatic);
            MachineState state = original.Capture();

            Parallel.ForEach(Tests, test =>
            {
                GlulxMachine expected = Start(ExecutionMode.Interpret);
                GlulxMachine copy = new(game);

                copy.Restore(state);

                EngineComparison.Play(expected, test, long.MaxValue);
                EngineComparison.Play(copy, test, long.MaxValue);
                EngineComparison.AssertSame(expected, copy);
            });

            EngineComparison.AssertSame(Start(ExecutionMode.Interpret), original);
        }

        /// <summary>In the middle of the code, and not where the game waits.</summary>
        [Theory]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void CanBeCapturedAnywhere(ExecutionMode mode)
        {
            GlulxMachine expected = Start(ExecutionMode.Interpret);
            GlulxMachine machine = Start(mode);

            EngineComparison.Play(expected, "all", long.MaxValue);
            machine.Glk.SendLine("all");

            while (machine.Run(5000) == StopReason.Limit)
            {
                GlulxMachine next = new(game, mode);

                next.Restore(machine.Capture());
                machine = next;
            }

            EngineComparison.AssertSame(expected, machine);
        }

        [Fact]
        public void KeepsWhetherTheGameIsOver()
        {
            GlulxMachine machine = Start(ExecutionMode.Automatic);
            MachineState before = machine.Capture();

            Assert.Equal(StopReason.Finished, EngineComparison.Play(machine, "quit", long.MaxValue));

            MachineState after = machine.Capture();

            machine.Restore(before);
            Assert.Equal(StopReason.Input, machine.Run());

            machine.Restore(after);
            Assert.Equal(StopReason.Finished, machine.Run());
        }

        [Fact]
        public void StatesOfOtherGamesAreRefused()
        {
            GlulxGame other = GlulxGame.Load(Path.Combine(AppContext.BaseDirectory, "Stories", "glulxercise.ulx"));

            Assert.Throws<ArgumentException>(() => new GlulxMachine(other).Restore(Start(ExecutionMode.Interpret).Capture()));
        }

        private GlulxMachine Start(ExecutionMode mode)
        {
            GlulxMachine machine = new(game, mode);

            machine.SeedRandom(1);
            machine.Run();

            return machine;
        }
    }
}
