using System.Text;

namespace GLR.Tests
{
    public class TracingTests
    {
        private readonly GlulxGame game = GlulxGame.Load(Path.Combine(AppContext.BaseDirectory, "Stories", "glulxercise.ulx"));

        [Fact]
        public void PrintedTextIsTold()
        {
            GlulxMachine machine = new(game);
            StringBuilder told = new();

            machine.Glk.TextPrinted = (window, character) => told.Append((char)character);
            machine.Run();

            Assert.NotEmpty(told.ToString());
            Assert.Equal(TextOf(machine), told.ToString());
        }

        [Fact]
        public void CallsFromBeforeAreNotNew()
        {
            GlulxMachine machine = new(game) { TracesCalls = true };

            machine.Run();

            // the first function is called before anything can be traced
            List<GlulxCall> calls = machine.GetCalls();

            Assert.True(calls.Count > 1);
            Assert.All(calls.Skip(1), call => Assert.True(call.IsNew));
            Assert.Equal(0u, calls[0].ReturnAddress);

            machine.Restore(machine.Capture());

            Assert.Equal(calls.Select(call => call.ReturnAddress), machine.GetCalls().Select(call => call.ReturnAddress));
            Assert.All(machine.GetCalls(), call => Assert.False(call.IsNew));
        }

        [Fact]
        public void InterpretedAndCompiledCodeMakeTheSameCalls() =>
            Assert.Equal(TraceOf(ExecutionMode.Interpret), TraceOf(ExecutionMode.Compile));

        /// <summary>What's running at each character that a command prints, from the state before it.</summary>
        private List<string> TraceOf(ExecutionMode mode)
        {
            GlulxMachine machine = new(game, mode);

            machine.Run();
            machine.Restore(machine.Capture());

            List<string> trace = [];

            machine.TracesCalls = true;
            machine.Glk.TextPrinted = (_, _) => trace.Add(string.Join(' ', machine.GetCalls()));

            machine.Glk.SendLine("arith");
            machine.Run();

            Assert.NotEmpty(trace);
            Assert.Contains(trace, calls => calls.Contains("IsNew = True"));

            return trace;
        }

        private static string TextOf(GlulxMachine machine) => string.Concat(machine.Glk.Windows
            .Where(window => window.Kind == GlkWindowKind.TextBuffer)
            .SelectMany(window => window.Text)
            .Select(run => run.Text));
    }
}
