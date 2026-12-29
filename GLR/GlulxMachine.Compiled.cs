using System.Runtime.CompilerServices;

namespace GLR
{
    // What compiled code calls. .NET would try to inline these at every call, although they are too large: compiling took twice as long.
    public partial class GlulxMachine
    {
        // Deeper calls go by the loop in RunCompiled, so that a game can't fill .NET's stack
        private const int MaxDepth = 200;

        private const int FunctionCacheSize = 1 << 10;

        private const uint NoFrame = uint.MaxValue;

        // stands for the instruction after the function that a loop runs
        private static readonly Instruction Returned = Instruction.CreateMarker();

        // functions that were called by an address that isn't a constant
        private readonly Function?[] functionCache = new Function?[FunctionCacheSize];

        // instructions left to run. Compiled code only looks at it now and then, so it can get below zero
        internal int remaining;

        private int depth;

        // The loop that runs now stops when the function with this frame returns
        private uint returnFrame = NoFrame;

        // Set when another state replaced the stack, so that all code that runs has to return
        private bool isReplaced;

        /// <summary>What the last function returned.</summary>
        internal uint result;

        /// <summary>The same as <see cref="Interpret"/>, but with compiled code where there is any.</summary>
        private int RunCompiled(int count)
        {
            remaining = count;
            depth = 0;

            // Whatever was replaced, nothing runs now that depends on it
            isReplaced = false;

            try
            {
                RunLoop(NoFrame);
            }
            catch (GlulxException)
            {
                IsFinished = true;

                throw;
            }

            return remaining;
        }

        /// <summary>Runs from the current instruction on, in compiled code or interpreted, whichever there is.</summary>
        /// <param name="frame">The frame of a function, to stop when it returns.</param>
        /// <returns>The same as <see cref="CompiledCode.Run"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private bool RunLoop(uint frame)
        {
            uint oldFrame = returnFrame;
            Instruction? instruction = current;

            returnFrame = frame;

            try
            {
                while (remaining > 0 && instruction != null && waitingStore == null && !isReplaced)
                {
                    if (instruction.Entry is CodeEntry entry && entry.Code.LocalsSize == valuesStart - localsStart)
                    {
                        if (entry.Code.Run(this, entry.Index))
                        {
                            instruction = Return(result);
                        }
                        else
                        {
                            instruction = current;
                        }
                    }
                    else
                    {
                        remaining--;
                        instruction = Execute(instruction);
                    }

                    if (instruction == Returned)
                    {
                        return true;
                    }
                }
            }
            catch (Exception exception) when (IsGameError(exception))
            {
                throw new GlulxException(exception.Message, instruction?.Address ?? 0, exception);
            }
            finally
            {
                returnFrame = oldFrame;
            }

            current = instruction;

            return false;
        }

        /// <summary>Has a function compiled that's going to run, now or later or not at all.</summary>
        private void PrepareCode(Function function)
        {
            if (mode == ExecutionMode.Compile)
            {
                function.Compile(Game, memory);
            }
            else if (mode == ExecutionMode.Automatic)
            {
                function.CountCall(Game, memory);
            }
        }

        private static bool IsGameError(Exception exception) =>
            exception is GlulxException { Address: null } or IndexOutOfRangeException or ArgumentException;

        /// <summary>Has the machine go on at an address, after compiled code returned.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void StopAt(uint address) => current = FindInstruction(address);

        /// <summary>Has the interpreter run one instruction.</summary>
        /// <returns>Whether to go on with the next one. If not, the code has to return.</returns>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool ExecuteForCompiled(Instruction instruction)
        {
            Instruction? next = Execute(instruction);

            if (waitingStore == null && next != null && next.Address == instruction.NextAddress)
            {
                return true;
            }

            current = next;

            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal Function FindFunction(uint address)
        {
            ref Function? cached = ref functionCache[(address ^ (address >> 10)) % FunctionCacheSize];

            if (cached != null && cached.Address == address)
            {
                return cached;
            }

            Function function = Game.GetFunction(memory, address);

            // Others can change
            if (function.Id != 0)
            {
                cached = function;
            }

            return function;
        }

        /// <summary>Calls a function with the first of <see cref="arguments"/>.</summary>
        /// <returns>Whether it returned. If not, the code that called it has to return too.</returns>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool CallFromCompiled(Function function, uint count, uint storeKind, uint storeValue, uint nextAddress)
        {
            uint accelerated = FindAcceleration(function);

            if (accelerated != 0)
            {
                result = RunAccelerated(accelerated, count);

                return true;
            }

            uint oldStack = stackPointer;
            uint oldFrame = framePointer;
            uint oldLocals = localsStart;
            uint oldValues = valuesStart;

            PushStub(storeKind, storeValue, nextAddress);
            MakeFrame(function, count);

            if (!RunFunction(function))
            {
                return false;
            }

            stackPointer = oldStack;
            framePointer = oldFrame;
            localsStart = oldLocals;
            valuesStart = oldValues;

            return true;
        }

        /// <summary>Goes on with another function in place of the current one.</summary>
        /// <returns>The same as <see cref="CompiledCode.Run"/>.</returns>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool TailCallFromCompiled(Function function, uint count)
        {
            uint accelerated = FindAcceleration(function);

            if (accelerated != 0)
            {
                result = RunAccelerated(accelerated, count);

                return true;
            }

            stackPointer = framePointer;
            MakeFrame(function, count);

            return RunFunction(function);
        }

        private bool RunFunction(Function function)
        {
            if (function.Code == null)
            {
                PrepareCode(function);
            }

            CompiledCode? code = function.Code;

            if (remaining <= 0 || depth >= MaxDepth)
            {
                current = function.GetFirst(Game, memory);

                return false;
            }

            depth++;

            bool hasReturned;

            if (code == null)
            {
                current = function.GetFirst(Game, memory);
                hasReturned = RunLoop(framePointer);
            }
            else
            {
                try
                {
                    hasReturned = code.Run(this, 0);
                }
                catch (Exception exception) when (IsGameError(exception))
                {
                    throw new GlulxException(exception.Message, function.Address, exception);
                }
            }

            depth--;

            return hasReturned;
        }

        // ---- calculations ----

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static uint Divide(uint dividend, uint divisor)
        {
            CheckDivision(dividend, divisor);

            return (uint)((int)dividend / (int)divisor);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static uint GetRemainder(uint dividend, uint divisor)
        {
            CheckDivision(dividend, divisor);

            return (uint)((int)dividend % (int)divisor);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint ShiftLeft(uint value, uint places) => places < 32 ? value << (int)places : 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint ShiftRight(uint value, uint places) => places < 32 ? value >> (int)places : 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint ShiftSignedRight(uint value, uint places) => (uint)((int)value >> (int)Math.Min(places, 31));
    }
}
