using System.Text;

namespace GLR.Tests
{
    /// <summary>Andrew Plotkin's test game for interpreters, which tries nearly every instruction.</summary>
    public class GlulxerciseTests
    {
        private static readonly GlulxGame Game = LoadGame();

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void PassesAllTests(ExecutionMode mode)
        {
            string text = Play(CreateMachine(mode), "all");

            Assert.Contains("All tests passed.", text);
            Assert.DoesNotContain("FAIL", text);
        }

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void MachinesOfOneGameRunInParallel(ExecutionMode mode)
        {
            string[] texts = new string[8];

            Parallel.For(0, texts.Length, i => texts[i] = Play(CreateMachine(mode), "all"));

            Assert.All(texts, text => Assert.Contains("All tests passed.", text));
        }

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void RunsInSteps(ExecutionMode mode)
        {
            GlulxMachine machine = CreateMachine(mode);

            machine.Run();
            machine.Glk.SendLine("arith");

            int steps = 0;

            while (machine.Run(100) == StopReason.Limit)
            {
                steps++;
            }

            Assert.True(steps > 10);
            Assert.Contains("Passed.", GetText(machine));
        }

        [Fact]
        public void LimitIsExactForTheInterpreter()
        {
            GlulxMachine machine = CreateMachine(ExecutionMode.Interpret);

            Assert.Equal(StopReason.Limit, machine.Run(123));
            Assert.Equal(123, machine.InstructionCount);
        }

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void CanBeCanceledAndGoesOn(ExecutionMode mode)
        {
            GlulxMachine machine = CreateMachine(mode);

            Assert.Throws<OperationCanceledException>(() => machine.Run(cancellation: new CancellationToken(canceled: true)));
            Assert.Equal(StopReason.Input, machine.Run());
        }

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void WaitsUntilThereIsInput(ExecutionMode mode)
        {
            GlulxMachine machine = CreateMachine(mode);

            Assert.Equal(StopReason.Input, machine.Run());

            long count = machine.InstructionCount;

            Assert.Equal(StopReason.Input, machine.Run());
            Assert.Equal(count, machine.InstructionCount);
        }

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void Finishes(ExecutionMode mode)
        {
            GlulxMachine machine = CreateMachine(mode);

            machine.Run();
            machine.Glk.SendLine("quit");

            Assert.Equal(StopReason.Finished, machine.Run());
            Assert.True(machine.IsFinished);
            Assert.Equal(StopReason.Finished, machine.Run());
        }

        [Fact]
        public void ShowsWhatThePlayerTyped()
        {
            GlulxMachine machine = CreateMachine();

            machine.Run();
            machine.Glk.SendLine("help");
            machine.Run();

            GlkRun first = machine.Glk.Windows.First().Text[0];

            Assert.Equal(new GlkRun("help\n", GlkStyle.Input), first);
        }

        [Theory]
        [InlineData(ExecutionMode.Automatic)]
        [InlineData(ExecutionMode.Compile)]
        [InlineData(ExecutionMode.Interpret)]
        public void TextIsNotRepeatedWhenTheScreenChanges(ExecutionMode mode)
        {
            GlulxMachine machine = CreateMachine(mode);

            machine.Run();
            Assert.NotEqual("", GetText(machine));

            machine.Glk.SetScreenSize(100, 40);

            Assert.Equal(StopReason.Input, machine.Run());
            Assert.Equal("", GetText(machine));
            Assert.Equal(100, machine.Glk.Windows.First().Width);

            // a line that comes after the change, but before the game knows of it, is still shown
            machine.Glk.SetScreenSize(80, 40);
            machine.Glk.SendLine("arith");
            machine.Run();

            Assert.StartsWith("arith\n", GetText(machine));
            Assert.Contains("Passed.", GetText(machine));
        }

        [Theory]
        [InlineData(ExecutionMode.Compile, long.MaxValue)]
        [InlineData(ExecutionMode.Automatic, long.MaxValue)]
        [InlineData(ExecutionMode.Compile, 1000)]
        [InlineData(ExecutionMode.Automatic, 1000)]
        [InlineData(ExecutionMode.Compile, 1)]
        public void EnginesDoTheSame(ExecutionMode mode, long limit)
        {
            // its own copy of the game, so that nothing is compiled yet
            EngineComparison comparison = new(LoadGame(), mode);

            comparison.Play(null, limit);

            // one test at a time, and then all of them again, in the same functions
            string list = comparison.Text[comparison.Text.IndexOf("one of the following test options", StringComparison.Ordinal)..];

            foreach (string test in list.Split('"').Where((_, i) => i % 2 == 1).Append("all"))
            {
                Assert.Equal(StopReason.Input, comparison.Play(test, limit));
            }
        }

        [Fact]
        public void DamagedStoriesAreRefused()
        {
            byte[] story = Game.Image[..1000];

            Assert.Throws<GlulxException>(() => GlulxGame.Load(story));
            Assert.Throws<GlulxException>(() => GlulxGame.Load(Encoding.ASCII.GetBytes("This isn't a story.")));
            Assert.Throws<GlulxException>(() => GlulxGame.Load([]));
        }

        private static GlulxGame LoadGame() =>
            GlulxGame.Load(Path.Combine(AppContext.BaseDirectory, "Stories", "glulxercise.ulx"));

        private static GlulxMachine CreateMachine(ExecutionMode mode = ExecutionMode.Automatic)
        {
            GlulxMachine machine = new(Game, mode);

            machine.SeedRandom(1);

            return machine;
        }

        private static string Play(GlulxMachine machine, string command)
        {
            machine.Run();
            machine.Glk.SendLine(command);
            machine.Run();

            return GetText(machine);
        }

        private static string GetText(GlulxMachine machine) =>
            string.Concat(machine.Glk.Windows.SelectMany(window => window.Text).Select(run => run.Text));
    }
}
