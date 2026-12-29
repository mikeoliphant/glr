namespace GLR
{
    /// <summary>A function that's running, as <see cref="GlulxMachine.GetCalls"/> tells.</summary>
    /// <param name="ReturnAddress">Where the function that called it goes on after it. Zero for the first one.</param>
    /// <param name="Function">Its address. Zero if it isn't known: the call was made before they were traced.</param>
    public readonly record struct GlulxCall(uint ReturnAddress, uint Function)
    {
        /// <summary>Whether it was called since calls are traced, or the machine was last set to a state.</summary>
        public bool IsNew => Function != 0;
    }

    public partial class GlulxMachine
    {
        // The calls since they're traced, by the place of their frame on the stack. Those that have returned are only removed when
        // another frame takes their place: no frame that was there before can be at the same one.
        private readonly List<(uint Frame, uint Function)> tracedCalls = [];
        private bool tracesCalls;

        /// <summary>
        /// Whether to note which functions are called, for <see cref="GetCalls"/>. It makes calls a little slower. Not part of a state.
        /// </summary>
        public bool TracesCalls
        {
            get => tracesCalls;
            set
            {
                tracesCalls = value;
                tracedCalls.Clear();
            }
        }

        /// <summary>The functions that are running, the first one first. Also right while <see cref="Glk.TextPrinted"/> is called.</summary>
        public List<GlulxCall> GetCalls()
        {
            List<GlulxCall> calls = [];
            int traced = tracedCalls.Count - 1;

            if (stackPointer == 0)
            {
                return calls;
            }

            for (uint frame = framePointer; ; frame = ReadStack(frame - 4))
            {
                while (traced >= 0 && tracedCalls[traced].Frame > frame)
                {
                    traced--;
                }

                uint function = traced >= 0 && tracedCalls[traced].Frame == frame ? tracedCalls[traced].Function : 0;

                // there's a call stub before each frame but the first
                if (frame < StubSize)
                {
                    calls.Add(new GlulxCall(0, function));

                    break;
                }

                calls.Add(new GlulxCall(ReadStack(frame - 8), function));
            }

            calls.Reverse();

            return calls;
        }

        private void TraceCall(uint function)
        {
            while (tracedCalls.Count > 0 && tracedCalls[^1].Frame >= framePointer)
            {
                tracedCalls.RemoveAt(tracedCalls.Count - 1);
            }

            tracedCalls.Add((framePointer, function));
        }
    }
}
