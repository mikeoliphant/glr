using System.Runtime.CompilerServices;

namespace GLR
{
    public partial class GlulxMachine
    {
        private const uint GlulxVersion = 0x00030103;
        private const uint InterpreterVersion = 0x00000100;

        /// <summary>
        /// Runs instructions, from <see cref="current"/> on, until this many have run, the game is over, or it waits for something.
        /// </summary>
        /// <returns>How many it didn't run.</returns>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private int Interpret(int count)
        {
            Instruction? instruction = current;

            try
            {
                while (count > 0 && instruction != null)
                {
                    count--;

                    Instruction? next = Execute(instruction);

                    instruction = next;

                    if (waitingStore != null)
                    {
                        break;
                    }
                }
            }
            catch (Exception exception) when (IsGameError(exception))
            {
                IsFinished = true;

                throw new GlulxException(exception.Message, instruction?.Address ?? 0, exception);
            }

            current = instruction;

            return count;
        }

        /// <summary>Runs one instruction.</summary>
        /// <returns>The next one, or null if the game is over.</returns>
        // Large loops that run from the start: without this, .NET leaves them slow for as long as it is busy compiling
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private Instruction? Execute(Instruction instruction)
        {
            uint a;
            uint b;
            uint offset;

            switch (instruction.Opcode)
            {
                case Opcode.Nop:
                    break;

                // ---- integers ----

                case Opcode.Add:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, a + b);
                    break;

                case Opcode.Sub:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, a - b);
                    break;

                case Opcode.Mul:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, a * b);
                    break;

                case Opcode.Div:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    CheckDivision(a, b);
                    Store(instruction.C, (uint)((int)a / (int)b));
                    break;

                case Opcode.Mod:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    CheckDivision(a, b);
                    Store(instruction.C, (uint)((int)a % (int)b));
                    break;

                case Opcode.Neg:
                    Store(instruction.B, 0 - Load(instruction.A));
                    break;

                case Opcode.BitAnd:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, a & b);
                    break;

                case Opcode.BitOr:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, a | b);
                    break;

                case Opcode.BitXor:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, a ^ b);
                    break;

                case Opcode.BitNot:
                    Store(instruction.B, ~Load(instruction.A));
                    break;

                case Opcode.ShiftL:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, b < 32 ? a << (int)b : 0);
                    break;

                case Opcode.UShiftR:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, b < 32 ? a >> (int)b : 0);
                    break;

                case Opcode.SShiftR:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, (uint)((int)a >> (int)Math.Min(b, 31)));
                    break;

                // ---- branches ----

                case Opcode.Jump:
                    offset = Load(instruction.A);

                    return Branch(instruction, instruction.A, offset);

                case Opcode.JumpAbs:
                    return FindInstruction(Load(instruction.A));

                case Opcode.Jz:
                    a = Load(instruction.A);
                    offset = Load(instruction.B);

                    if (a == 0)
                    {
                        return Branch(instruction, instruction.B, offset);
                    }

                    break;

                case Opcode.Jnz:
                    a = Load(instruction.A);
                    offset = Load(instruction.B);

                    if (a != 0)
                    {
                        return Branch(instruction, instruction.B, offset);
                    }

                    break;

                case >= Opcode.Jeq and <= Opcode.JleU:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    offset = Load(instruction.C);

                    bool isTrue = instruction.Opcode switch
                    {
                        Opcode.Jeq => a == b,
                        Opcode.Jne => a != b,
                        Opcode.Jlt => (int)a < (int)b,
                        Opcode.Jge => (int)a >= (int)b,
                        Opcode.Jgt => (int)a > (int)b,
                        Opcode.Jle => (int)a <= (int)b,
                        Opcode.JltU => a < b,
                        Opcode.JgeU => a >= b,
                        Opcode.JgtU => a > b,
                        _ => a <= b,
                    };

                    if (isTrue)
                    {
                        return Branch(instruction, instruction.C, offset);
                    }

                    break;

                // ---- functions ----

                case Opcode.Call:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    PopArguments(b);

                    return Call(instruction, a, b, instruction.C);

                case Opcode.CallF:
                    a = Load(instruction.A);

                    return Call(instruction, a, 0, instruction.B);

                case Opcode.CallFI:
                    a = Load(instruction.A);
                    arguments[0] = Load(instruction.B);

                    return Call(instruction, a, 1, instruction.C);

                case Opcode.CallFII:
                    a = Load(instruction.A);
                    arguments[0] = Load(instruction.B);
                    arguments[1] = Load(instruction.C);

                    return Call(instruction, a, 2, instruction.Operands[3]);

                case Opcode.CallFIII:
                    a = Load(instruction.A);
                    arguments[0] = Load(instruction.B);
                    arguments[1] = Load(instruction.C);
                    arguments[2] = Load(instruction.Operands[3]);

                    return Call(instruction, a, 3, instruction.Operands[4]);

                case Opcode.Return:
                    return Return(Load(instruction.A));

                case Opcode.TailCall:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    PopArguments(b);

                    if (TryAccelerate(a, b, out uint tailResult))
                    {
                        return Return(tailResult);
                    }

                    stackPointer = framePointer;

                    return Enter(a, b);

                case Opcode.Catch:
                    offset = Load(instruction.B);
                    PushStub((uint)instruction.A.Kind, instruction.A.Value, instruction.NextAddress);
                    Store(instruction.A, stackPointer);

                    return Branch(instruction, instruction.B, offset);

                case Opcode.Throw:
                    a = Load(instruction.A);
                    b = Load(instruction.B);

                    if (b > stackPointer || b < StubSize)
                    {
                        throw new GlulxException($"There's nothing to catch what is thrown to 0x{b:X}.");
                    }

                    isReplaced = true;
                    stackPointer = b;
                    callerCount = 0;

                    return PopStub(a);

                // ---- copying ----

                case Opcode.Copy:
                    Store(instruction.B, Load(instruction.A));
                    break;

                case Opcode.CopyS:
                    CopyShort(instruction.A, instruction.B);
                    break;

                case Opcode.CopyB:
                    CopyByte(instruction.A, instruction.B);
                    break;

                case Opcode.SexS:
                    Store(instruction.B, (uint)(short)Load(instruction.A));
                    break;

                case Opcode.SexB:
                    Store(instruction.B, (uint)(sbyte)Load(instruction.A));
                    break;

                case Opcode.ALoad:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, memory.ReadWord(a + 4 * b));
                    break;

                case Opcode.ALoadS:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, memory.ReadShort(a + 2 * b));
                    break;

                case Opcode.ALoadB:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, memory.ReadByte(a + b));
                    break;

                case Opcode.ALoadBit:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, memory.ReadBit(a, b));
                    break;

                case Opcode.AStore:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    memory.WriteWord(a + 4 * b, Load(instruction.C));
                    break;

                case Opcode.AStoreS:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    memory.WriteShort(a + 2 * b, (ushort)Load(instruction.C));
                    break;

                case Opcode.AStoreB:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    memory.WriteByte(a + b, (byte)Load(instruction.C));
                    break;

                case Opcode.AStoreBit:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    memory.WriteBit(a, b, Load(instruction.C));
                    break;

                // ---- the stack ----

                case Opcode.StkCount:
                    Store(instruction.A, StackCount);
                    break;

                case Opcode.StkPeek:
                    a = Load(instruction.A);

                    if (a >= StackCount)
                    {
                        ThrowStackUnderflow();
                    }

                    Store(instruction.B, ReadStack(stackPointer - 4 * (a + 1)));
                    break;

                case Opcode.StkSwap:
                    RollStack(2, 1);
                    break;

                case Opcode.StkRoll:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    RollStack(a, (int)b);
                    break;

                case Opcode.StkCopy:
                    a = Load(instruction.A);
                    CheckStackCount(a);

                    for (uint i = 0; i < a; i++)
                    {
                        Push(ReadStack(stackPointer - 4 * a));
                    }

                    break;

                // ---- printing ----

                case Opcode.StreamChar:
                    return PrintCharacter((byte)Load(instruction.A), instruction);

                case Opcode.StreamUniChar:
                    return PrintCharacter(Load(instruction.A), instruction);

                case Opcode.StreamNum:
                    return PrintNumber((int)Load(instruction.A), 0, instruction);

                case Opcode.StreamStr:
                    return PrintString(Load(instruction.A), StringKind.New, 0, instruction);

                case Opcode.GetStringTbl:
                    Store(instruction.A, stringTable);
                    break;

                case Opcode.SetStringTbl:
                    stringTable = Load(instruction.A);
                    break;

                case Opcode.GetIOSys:
                    Store(instruction.A, (uint)ioSystem);
                    Store(instruction.B, ioRock);
                    break;

                case Opcode.SetIOSys:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    ioSystem = a is (uint)IOSystem.Filter or (uint)IOSystem.Glk ? (IOSystem)a : IOSystem.None;
                    ioRock = ioSystem == IOSystem.Filter ? b : 0;
                    break;

                // ---- the machine ----

                case Opcode.Gestalt:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    Store(instruction.C, GetGestalt(a, b));
                    break;

                case Opcode.DebugTrap:
                    throw new GlulxException($"The game stopped itself with {Load(instruction.A)}.");

                case Opcode.GetMemSize:
                    Store(instruction.A, memory.Size);
                    break;

                case Opcode.SetMemSize:
                    a = Load(instruction.A);
                    Store(instruction.B, SetMemorySize(a) ? 0u : 1);
                    break;

                case Opcode.Random:
                    a = Load(instruction.A);

                    Store(instruction.B, (int)a switch
                    {
                        0 => random.Next(),
                        > 0 => random.Next() % a,
                        _ => 0 - random.Next() % (0 - a),
                    });

                    break;

                case Opcode.SetRandom:
                    a = Load(instruction.A);
                    random.Seed(a != 0 ? a : randomSeed);
                    break;

                case Opcode.Verify:
                    Store(instruction.A, Game.Verify() ? 0u : 1);
                    break;

                case Opcode.Glk:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    PopArguments(b);

                    uint glkResult = Glk.Call(a, arguments.AsSpan(0, (int)b));

                    if (IsFinished)
                    {
                        return null;
                    }

                    if (Glk.IsWaiting)
                    {
                        waitingStore = instruction.C;
                    }
                    else
                    {
                        Store(instruction.C, glkResult);
                    }

                    break;

                // ---- saving ----

                case Opcode.Quit:
                    Finish();

                    return null;

                case Opcode.Restart:
                    Restart();

                    return current;

                case Opcode.Save:
                    a = Load(instruction.A);
                    PushStub(instruction.B, instruction);

                    return PopStub(Save(a) ? 0u : 1);

                case Opcode.Restore:
                    a = Load(instruction.A);

                    if (Restore(a))
                    {
                        return PopStub(uint.MaxValue);
                    }

                    Store(instruction.B, 1);
                    break;

                case Opcode.SaveUndo:
                    PushStub(instruction.A, instruction);
                    SaveUndo();

                    return PopStub(0);

                case Opcode.RestoreUndo:
                    if (RestoreUndo())
                    {
                        return PopStub(uint.MaxValue);
                    }

                    Store(instruction.A, 1);
                    break;

                case Opcode.HasUndo:
                    Store(instruction.A, undoStates.Count > 0 ? 0u : 1);
                    break;

                case Opcode.DiscardUndo:
                    if (undoStates.Count > 0)
                    {
                        undoStates.RemoveAt(undoStates.Count - 1);
                    }

                    break;

                case Opcode.Protect:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    protectedStart = b == 0 ? 0 : a;
                    protectedLength = b;
                    break;

                // ---- memory ----

                case Opcode.MZero:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    memory.Clear(b, a);
                    break;

                case Opcode.MCopy:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    memory.Copy(b, Load(instruction.C), a);
                    break;

                case Opcode.MAlloc:
                    Store(instruction.B, heap.Allocate(Load(instruction.A)));
                    break;

                case Opcode.MFree:
                    heap.Free(Load(instruction.A));
                    break;

                case Opcode.LinearSearch:
                    LoadValues(instruction, 7);
                    Store(instruction.Operands[7],
                        LinearSearch(values[0], values[1], values[2], values[3], values[4], values[5], (SearchOptions)values[6]));
                    break;

                case Opcode.BinarySearch:
                    LoadValues(instruction, 7);
                    Store(instruction.Operands[7],
                        BinarySearch(values[0], values[1], values[2], values[3], values[4], values[5], (SearchOptions)values[6]));
                    break;

                case Opcode.LinkedSearch:
                    LoadValues(instruction, 6);
                    Store(instruction.Operands[6],
                        LinkedSearch(values[0], values[1], values[2], values[3], values[4], (SearchOptions)values[5]));
                    break;

                case Opcode.AccelFunc:
                    a = Load(instruction.A);
                    b = Load(instruction.B);
                    SetAcceleration(b, a);
                    break;

                case Opcode.AccelParam:
                    a = Load(instruction.A);
                    b = Load(instruction.B);

                    if (a < accelerationParameters.Length)
                    {
                        accelerationParameters[a] = b;
                    }

                    break;

                default:
                    return ExecuteFloat(instruction);
            }

            return instruction.GetNext(Game, memory);
        }

        private static void CheckDivision(uint dividend, uint divisor)
        {
            if (divisor == 0)
            {
                throw new GlulxException("Division by zero.");
            }

            if (dividend == 0x80000000 && divisor == uint.MaxValue)
            {
                throw new GlulxException("Dividing the smallest number by -1.");
            }
        }

        private bool SetMemorySize(uint size)
        {
            if (heap.IsActive || size < Game.MemoryEnd || size > GlulxMemory.MaxSize || (size & 0xFF) != 0)
            {
                return false;
            }

            memory.Resize(size);

            return true;
        }

        private uint GetGestalt(uint selector, uint argument) => selector switch
        {
            0 => GlulxVersion,
            1 => InterpreterVersion,

            // resizing memory, undo, Unicode, mzero and mcopy, malloc
            2 or 3 or 5 or 6 or 7 => 1,

            4 => argument <= (uint)IOSystem.Glk ? 1u : 0,
            8 => heap.Start,

            // accelerated functions, and which ones
            9 => 1,
            10 => IsAcceleratedFunction(argument) ? 1u : 0,

            // floats, hasundo and discardundo, doubles
            11 or 12 or 13 => 1,
            _ => 0,
        };
    }
}
