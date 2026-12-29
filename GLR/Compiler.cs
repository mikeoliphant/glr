using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;

namespace GLR
{
    /// <summary>
    /// Translates a function to .NET code. Instructions that are used a lot are translated themselves. All others call the interpreter
    /// for that one instruction.
    /// </summary>
    /// <remarks>
    /// Local variables are .NET variables, read from the machine's stack when the code is entered. They're written back, if they can have
    /// changed, before anything that can look at them. Values that are pushed are kept in .NET variables too, until the end of a block.
    /// </remarks>
    internal class Compiler
    {
        // as many as fit in a set. The rest is always read from the stack
        private const int MaxVariables = 128;
        private const uint WordSize = 4;

        private const BindingFlags AnyMember =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly FieldInfo StackField = FindField(nameof(GlulxMachine.stack));
        private static readonly FieldInfo LocalsStartField = FindField(nameof(GlulxMachine.localsStart));
        private static readonly FieldInfo MemoryField = FindField(nameof(GlulxMachine.memory));
        private static readonly FieldInfo ArgumentsField = FindField(nameof(GlulxMachine.arguments));
        private static readonly FieldInfo RemainingField = FindField(nameof(GlulxMachine.remaining));
        private static readonly FieldInfo ResultField = FindField(nameof(GlulxMachine.result));

        private static readonly MethodInfo ReverseMethod =
            typeof(BinaryPrimitives).GetMethod(nameof(BinaryPrimitives.ReverseEndianness), [typeof(uint)])!;

        private readonly GlulxGame game;
        private readonly GlulxMemory memory;
        private readonly Function function;
        private readonly uint localsSize;

        private readonly SortedDictionary<uint, Block> blocks = [];
        private readonly Dictionary<uint, Instruction> found = [];

        // what the code refers to
        private readonly List<Instruction> instructions = [];
        private readonly List<Function> functions = [];

        // addresses where the code can be entered besides its start, in the order of their numbers
        private readonly List<Block> entries = [];

        private readonly DynamicMethod method;
        private readonly ILGenerator il;
        private readonly LocalBuilder?[] variables = new LocalBuilder?[MaxVariables];
        private readonly LocalBuilder memoryVariable;
        private readonly LocalBuilder localsVariable;
        private readonly LocalBuilder valueVariable;
        private readonly Label stopLabel;

        // values that were pushed in this block, and variables by how deep they are
        private readonly List<LocalBuilder> pushed = [];
        private readonly List<LocalBuilder> pushedVariables = [];

        // code for branches that need more than a jump, put after everything else
        private readonly Queue<Action> outOfLine = new();

        private Compiler(GlulxGame game, GlulxMemory memory, Function function)
        {
            this.game = game;
            this.memory = memory;
            this.function = function;

            localsSize = (uint)function.Frame.Length - function.LocalsStart;

            method = new DynamicMethod($"Glulx_{function.Address:X}", typeof(bool), [typeof(CompiledCode), typeof(GlulxMachine), typeof(int)],
                typeof(GlulxMachine).Module, skipVisibility: true);

            il = method.GetILGenerator();
            memoryVariable = il.DeclareLocal(typeof(GlulxMemory));
            localsVariable = il.DeclareLocal(typeof(byte).MakeByRefType());
            valueVariable = il.DeclareLocal(typeof(uint));
            stopLabel = il.DefineLabel();
        }

        /// <summary>How the code goes on after an instruction.</summary>
        private enum Flow
        {
            /// <summary>With the next one.</summary>
            Next,

            /// <summary>With the next one or another one, or by returning.</summary>
            Branch,

            Jump,
            Return,
            TailCall,

            /// <summary>With the next one, after a function of the game has run.</summary>
            Call,

            /// <summary>The interpreter does it, and it may go on anywhere.</summary>
            Interpret,
        }

        /// <summary>Compiles a function in ROM.</summary>
        /// <returns>The code, and the addresses of its entries after the first. Null if the function has to be interpreted.</returns>
        public static (CompiledCode Code, uint[] Entries)? Compile(GlulxGame game, GlulxMemory memory, Function function)
        {
            Compiler compiler = new(game, memory, function);

            if (!compiler.FindBlocks())
            {
                return null;
            }

            compiler.FindChanged();
            compiler.Generate();

            CompiledCode code = new(compiler.method, compiler.localsSize, compiler.instructions.ToArray(), compiler.functions.ToArray());

            return (code, compiler.entries.Select(entry => entry.Address).ToArray());
        }

        private static FieldInfo FindField(string name) => typeof(GlulxMachine).GetField(name, AnyMember)!;

        // ---- analysis ----

        /// <summary>Follows the code from the start, and divides it into blocks that are only entered at their start.</summary>
        /// <returns>False if the function does something with its local variables that isn't supported.</returns>
        private bool FindBlocks()
        {
            Stack<uint> unread = new([function.CodeStart]);

            GetBlock(function.CodeStart).IsTarget = true;

            while (unread.TryPop(out uint address))
            {
                if (found.ContainsKey(address))
                {
                    continue;
                }

                if (ReadFixed(address) is not Instruction instruction)
                {
                    // Not code, or code that can change: only a problem if the game gets there
                    GetBlock(address);

                    continue;
                }

                found.Add(address, instruction);

                if (instruction.Operands.Any(operand => operand.Kind == OperandKind.Local && operand.Value % WordSize != 0))
                {
                    return false;
                }

                Flow flow = GetFlow(instruction);

                if (flow is Flow.Branch or Flow.Jump && FindTarget(instruction) is uint target)
                {
                    Block block = GetBlock(target);

                    block.IsTarget = true;

                    // to be able to stop in a loop
                    if (target <= address)
                    {
                        AddEntry(block);
                    }

                    unread.Push(target);
                }

                if (flow is Flow.Jump or Flow.Return or Flow.TailCall)
                {
                    continue;
                }

                if (flow is Flow.Call or Flow.Interpret)
                {
                    AddEntry(GetBlock(instruction.NextAddress));
                }
                else if (flow == Flow.Branch)
                {
                    GetBlock(instruction.NextAddress);
                }

                unread.Push(instruction.NextAddress);
            }

            foreach (Block block in blocks.Values)
            {
                Fill(block);
            }

            foreach (Block block in blocks.Values.Where(block => block.Instructions.Count > 0))
            {
                Instruction last = block.Instructions[^1];

                if (GetFlow(last) is not (Flow.Jump or Flow.Return or Flow.TailCall))
                {
                    Block next = blocks[last.NextAddress];

                    next.TakesResult = !next.IsTarget && !next.HasPrevious && GetFlow(last) == Flow.Call &&
                        last.Operands[^1].Kind == OperandKind.Stack;

                    next.HasPrevious = true;
                }
            }

            return true;
        }

        private Instruction? ReadFixed(uint address)
        {
            if (address >= game.RamStart)
            {
                return null;
            }

            try
            {
                Instruction instruction = game.GetInstruction(memory, address);

                return instruction.IsFixed ? instruction : null;
            }
            catch (GlulxException)
            {
                return null;
            }
        }

        private Block GetBlock(uint address)
        {
            if (!blocks.TryGetValue(address, out Block? block))
            {
                block = new Block(address, il.DefineLabel());
                blocks.Add(address, block);
            }

            return block;
        }

        private void AddEntry(Block block)
        {
            if (block.EntryLabel == null)
            {
                block.EntryLabel = il.DefineLabel();
                entries.Add(block);
            }
        }

        private void Fill(Block block)
        {
            uint address = block.Address;

            while (found.TryGetValue(address, out Instruction? instruction))
            {
                block.Instructions.Add(instruction);
                address = instruction.NextAddress;

                if (GetFlow(instruction) != Flow.Next || blocks.ContainsKey(address))
                {
                    break;
                }
            }

            foreach (Instruction instruction in block.Instructions)
            {
                foreach (Operand operand in instruction.Operands)
                {
                    if (FindVariable(operand) is int index)
                    {
                        variables[index] ??= il.DeclareLocal(typeof(uint));
                    }
                }
            }
        }

        private Flow GetFlow(Instruction instruction)
        {
            // These fail, which the interpreter does
            if (instruction.Operands.Any(operand => operand.Kind == OperandKind.Local && (ulong)operand.Value + WordSize > localsSize))
            {
                return Flow.Interpret;
            }

            bool hasFixedTarget = instruction.Operands.Length > 0 && instruction.Operands[^1].Kind == OperandKind.Constant;

            switch (instruction.Opcode)
            {
                case Opcode.Nop:
                case >= Opcode.Add and <= Opcode.UShiftR:
                case Opcode.Copy or Opcode.SexS or Opcode.SexB:
                case >= Opcode.ALoad and <= Opcode.AStoreBit:
                    return Flow.Next;

                case Opcode.CopyS or Opcode.CopyB:
                    return instruction.A.Kind == OperandKind.Local || instruction.B.Kind == OperandKind.Local ? Flow.Interpret : Flow.Next;

                case Opcode.Jump or Opcode.JumpAbs:
                    return !hasFixedTarget ? Flow.Interpret : FindTarget(instruction) == null ? Flow.Return : Flow.Jump;

                case >= Opcode.Jz and <= Opcode.JleU:
                    return hasFixedTarget ? Flow.Branch : Flow.Interpret;

                case Opcode.Call or (>= Opcode.CallF and <= Opcode.CallFIII):
                    return Flow.Call;

                case Opcode.TailCall:
                    return Flow.TailCall;

                case Opcode.Return:
                    return Flow.Return;

                default:
                    return Flow.Interpret;
            }
        }

        /// <summary>The address that a jump or branch with a constant goes to. Null if it returns.</summary>
        private static uint? FindTarget(Instruction instruction)
        {
            uint offset = instruction.Operands[^1].Value;

            if (instruction.Opcode == Opcode.JumpAbs)
            {
                return offset;
            }

            return offset <= 1 ? null : instruction.NextAddress + offset - 2;
        }

        private static int? FindVariable(Operand operand) =>
            operand.Kind == OperandKind.Local && operand.Value / WordSize < MaxVariables ? (int)(operand.Value / WordSize) : null;

        /// <summary>Finds which variables can be different from what's on the machine's stack at the start of each block.</summary>
        private void FindChanged()
        {
            Queue<Block> unread = new(blocks.Values);

            while (unread.TryDequeue(out Block? block))
            {
                UInt128 changed = block.Changed;

                foreach (Instruction instruction in block.Instructions)
                {
                    changed = GetChangedAfter(instruction, changed);
                }

                foreach (Block next in FindNext(block))
                {
                    if ((next.Changed | changed) != next.Changed)
                    {
                        next.Changed |= changed;
                        unread.Enqueue(next);
                    }
                }
            }
        }

        private UInt128 GetChangedAfter(Instruction instruction, UInt128 changed)
        {
            switch (GetFlow(instruction))
            {
                case Flow.Interpret:
                    return 0;

                case Flow.Call:
                    changed = 0;
                    break;

                case Flow.Branch or Flow.Jump or Flow.Return or Flow.TailCall:
                    return changed;
            }

            // Only the last operand can be a store, for all that are translated
            bool isStore = instruction.Operands.Length > 0 && instruction.Opcode is not (>= Opcode.AStore and <= Opcode.AStoreBit);

            return isStore && FindVariable(instruction.Operands[^1]) is int index ? changed | (UInt128.One << index) : changed;
        }

        private IEnumerable<Block> FindNext(Block block)
        {
            if (block.Instructions.Count == 0)
            {
                yield break;
            }

            Instruction last = block.Instructions[^1];
            Flow flow = GetFlow(last);

            if (flow is Flow.Branch or Flow.Jump && FindTarget(last) is uint target)
            {
                yield return blocks[target];
            }

            if (flow is not (Flow.Jump or Flow.Return or Flow.TailCall))
            {
                yield return blocks[last.NextAddress];
            }
        }

        // ---- the code ----

        private void Generate()
        {
            GenerateStart();

            Block[] all = blocks.Values.ToArray();

            for (int i = 0; i < all.Length; i++)
            {
                GenerateBlock(all[i], i + 1 < all.Length ? all[i + 1] : null);
            }

            while (outOfLine.TryDequeue(out Action? generate))
            {
                generate();
            }

            foreach (Block entry in entries.Where(entry => entry.TakesResult))
            {
                // The result is on the machine's stack then
                il.MarkLabel(entry.EntryLabel!.Value);
                CallMachine(nameof(GlulxMachine.Pop));
                il.Emit(OpCodes.Stloc, GetPushedVariable(0));
                il.Emit(OpCodes.Br, entry.Label);
            }

            il.MarkLabel(stopLabel);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
        }

        private void GenerateStart()
        {
            // for CompiledCode.Prepare
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Blt, stopLabel);

            LoadField(MemoryField);
            il.Emit(OpCodes.Stloc, memoryVariable);

            if (localsSize > 0)
            {
                LoadField(StackField);
                LoadField(LocalsStartField);
                il.Emit(OpCodes.Ldelema, typeof(byte));
                il.Emit(OpCodes.Stloc, localsVariable);
            }

            ForEachVariable(UInt128.MaxValue, ReadVariable);

            if (entries.Count > 0)
            {
                Label start = blocks[function.CodeStart].Label;

                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Switch, [start, .. entries.Select(entry => entry.TakesResult ? entry.EntryLabel!.Value : entry.Label)]);
            }

            il.Emit(OpCodes.Br, blocks[function.CodeStart].Label);
        }

        private void GenerateBlock(Block block, Block? following)
        {
            il.MarkLabel(block.Label);
            pushed.Clear();

            if (block.TakesResult)
            {
                pushed.Add(GetPushedVariable(0));
            }

            if (block.Instructions.Count == 0)
            {
                GenerateStop(block.Address, block.Changed);

                return;
            }

            // The instructions that have run
            il.Emit(OpCodes.Ldarg_1);
            LoadField(RemainingField);
            LoadNumber((uint)block.Instructions.Count);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Stfld, RemainingField);

            UInt128 changed = block.Changed;

            foreach (Instruction instruction in block.Instructions)
            {
                UInt128 changedAfter = GetChangedAfter(instruction, changed);

                GenerateInstruction(instruction, changed);
                changed = changedAfter;
            }

            Instruction last = block.Instructions[^1];

            if (GetFlow(last) is Flow.Jump or Flow.Return or Flow.TailCall)
            {
                return;
            }

            Block next = blocks[last.NextAddress];

            if (!next.TakesResult)
            {
                WritePushed();
            }

            if (next != following)
            {
                il.Emit(OpCodes.Br, next.Label);
            }
        }

        /// <summary>Has the machine go on at an address by itself.</summary>
        private void GenerateStop(uint address, UInt128 changed)
        {
            WritePushed();
            ForEachVariable(changed, WriteVariable);

            il.Emit(OpCodes.Ldarg_1);
            LoadNumber(address);
            CallMethod(typeof(GlulxMachine), nameof(GlulxMachine.StopAt));
            il.Emit(OpCodes.Br, stopLabel);
        }

        private void GenerateInstruction(Instruction instruction, UInt128 changed)
        {
            switch (GetFlow(instruction))
            {
                case Flow.Interpret:
                    GenerateInterpreted(instruction, changed);
                    return;

                case Flow.Call:
                    GenerateCall(instruction, changed);
                    return;

                case Flow.TailCall:
                    GenerateTailCall(instruction);
                    return;

                case Flow.Branch:
                    GenerateBranch(instruction, changed);
                    return;

                case Flow.Jump:
                    WritePushed();
                    il.Emit(OpCodes.Br, FindTargetLabel(instruction, changed));
                    return;

                case Flow.Return:
                    // also a jump that returns, whose operand is the result then
                    GenerateReturn(() => Load(instruction.A));
                    return;
            }

            Operand a = instruction.A;
            Operand b = instruction.B;
            Operand c = instruction.C;

            switch (instruction.Opcode)
            {
                case Opcode.Nop:
                    break;

                case Opcode.Copy:
                    Store(b, () => Load(a));
                    break;

                case Opcode.Add:
                    StoreCalculated(instruction, OpCodes.Add);
                    break;

                case Opcode.Sub:
                    StoreCalculated(instruction, OpCodes.Sub);
                    break;

                case Opcode.Mul:
                    StoreCalculated(instruction, OpCodes.Mul);
                    break;

                case Opcode.BitAnd:
                    StoreCalculated(instruction, OpCodes.And);
                    break;

                case Opcode.BitOr:
                    StoreCalculated(instruction, OpCodes.Or);
                    break;

                case Opcode.BitXor:
                    StoreCalculated(instruction, OpCodes.Xor);
                    break;

                case Opcode.Neg:
                    StoreConverted(instruction, OpCodes.Neg);
                    break;

                case Opcode.BitNot:
                    StoreConverted(instruction, OpCodes.Not);
                    break;

                case Opcode.SexS:
                    StoreConverted(instruction, OpCodes.Conv_I2);
                    break;

                case Opcode.SexB:
                    StoreConverted(instruction, OpCodes.Conv_I1);
                    break;

                case Opcode.Div:
                    StoreByMethod(instruction, nameof(GlulxMachine.Divide));
                    break;

                case Opcode.Mod:
                    StoreByMethod(instruction, nameof(GlulxMachine.GetRemainder));
                    break;

                case Opcode.ShiftL:
                    StoreByMethod(instruction, nameof(GlulxMachine.ShiftLeft));
                    break;

                case Opcode.UShiftR:
                    StoreByMethod(instruction, nameof(GlulxMachine.ShiftRight));
                    break;

                case Opcode.SShiftR:
                    StoreByMethod(instruction, nameof(GlulxMachine.ShiftSignedRight));
                    break;

                case Opcode.CopyS:
                    Copy(instruction, nameof(GlulxMemory.ReadShort), nameof(GlulxMemory.WriteShort), OpCodes.Conv_U2);
                    break;

                case Opcode.CopyB:
                    Copy(instruction, nameof(GlulxMemory.ReadByte), nameof(GlulxMemory.WriteByte), OpCodes.Conv_U1);
                    break;

                case Opcode.ALoad:
                    Store(c, () => ReadArray(instruction, 4, nameof(GlulxMemory.ReadWord)));
                    break;

                case Opcode.ALoadS:
                    Store(c, () => ReadArray(instruction, 2, nameof(GlulxMemory.ReadShort)));
                    break;

                case Opcode.ALoadB:
                    Store(c, () => ReadArray(instruction, 1, nameof(GlulxMemory.ReadByte)));
                    break;

                case Opcode.ALoadBit:
                    Store(c, () =>
                    {
                        il.Emit(OpCodes.Ldloc, memoryVariable);
                        Load(a);
                        Load(b);
                        CallMethod(typeof(GlulxMemory), nameof(GlulxMemory.ReadBit));
                    });

                    break;

                case Opcode.AStore:
                    WriteArray(instruction, 4, nameof(GlulxMemory.WriteWord), null);
                    break;

                case Opcode.AStoreS:
                    WriteArray(instruction, 2, nameof(GlulxMemory.WriteShort), OpCodes.Conv_U2);
                    break;

                case Opcode.AStoreB:
                    WriteArray(instruction, 1, nameof(GlulxMemory.WriteByte), OpCodes.Conv_U1);
                    break;

                case Opcode.AStoreBit:
                    il.Emit(OpCodes.Ldloc, memoryVariable);
                    Load(a);
                    Load(b);
                    Load(c);
                    CallMethod(typeof(GlulxMemory), nameof(GlulxMemory.WriteBit));
                    break;

                default:
                    throw new InvalidOperationException($"{instruction.Opcode} isn't translated.");
            }
        }

        private void GenerateInterpreted(Instruction instruction, UInt128 changed)
        {
            WritePushed();
            ForEachVariable(changed, WriteVariable);

            il.Emit(OpCodes.Ldarg_1);
            LoadConstant(nameof(CompiledCode.Instructions), instructions, instruction);
            CallMethod(typeof(GlulxMachine), nameof(GlulxMachine.ExecuteForCompiled));
            il.Emit(OpCodes.Brfalse, stopLabel);

            // It may have stored to these
            foreach (Operand operand in instruction.Operands)
            {
                if (FindVariable(operand) is int index)
                {
                    ReadVariable(index);
                }
            }
        }

        private void GenerateBranch(Instruction instruction, UInt128 changed)
        {
            Load(instruction.A);

            if (instruction.Operands.Length > 2)
            {
                Load(instruction.B);
            }

            WritePushed();

            OpCode branch = instruction.Opcode switch
            {
                Opcode.Jz => OpCodes.Brfalse,
                Opcode.Jnz => OpCodes.Brtrue,
                Opcode.Jeq => OpCodes.Beq,
                Opcode.Jne => OpCodes.Bne_Un,
                Opcode.Jlt => OpCodes.Blt,
                Opcode.Jge => OpCodes.Bge,
                Opcode.Jgt => OpCodes.Bgt,
                Opcode.Jle => OpCodes.Ble,
                Opcode.JltU => OpCodes.Blt_Un,
                Opcode.JgeU => OpCodes.Bge_Un,
                Opcode.JgtU => OpCodes.Bgt_Un,
                _ => OpCodes.Ble_Un,
            };

            il.Emit(branch, FindTargetLabel(instruction, changed));
        }

        /// <summary>Where a branch jumps to. For one that returns or goes back, that's some code before the target.</summary>
        private Label FindTargetLabel(Instruction instruction, UInt128 changed)
        {
            uint? target = FindTarget(instruction);

            if (target > instruction.Address)
            {
                return blocks[target.Value].Label;
            }

            Label label = il.DefineLabel();

            outOfLine.Enqueue(() =>
            {
                il.MarkLabel(label);

                if (target == null)
                {
                    GenerateReturn(() => LoadNumber(instruction.Operands[^1].Value));

                    return;
                }

                LoadField(RemainingField);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Bgt, blocks[target.Value].Label);

                pushed.Clear();
                GenerateStop(target.Value, changed);
            });

            return label;
        }

        private void GenerateReturn(Action load)
        {
            il.Emit(OpCodes.Ldarg_1);
            load();
            il.Emit(OpCodes.Stfld, ResultField);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
        }

        private void GenerateCall(Instruction instruction, UInt128 changed)
        {
            Operand store = instruction.Operands[^1];

            il.Emit(OpCodes.Ldarg_1);
            LoadCallee(instruction.A);

            if (instruction.Opcode == Opcode.Call)
            {
                LoadPushedArguments(instruction.B);
            }
            else
            {
                int count = instruction.Operands.Length - 2;

                for (int i = 0; i < count; i++)
                {
                    LoadArgument(i, instruction.Operands[i + 1]);
                }

                LoadNumber((uint)count);
            }

            WritePushed();
            ForEachVariable(changed, WriteVariable);

            LoadNumber((uint)store.Kind);
            LoadNumber(store.Value);
            LoadNumber(instruction.NextAddress);
            CallMethod(typeof(GlulxMachine), nameof(GlulxMachine.CallFromCompiled));
            il.Emit(OpCodes.Brfalse, stopLabel);

            Store(store, () => LoadField(ResultField));
        }

        private void GenerateTailCall(Instruction instruction)
        {
            il.Emit(OpCodes.Ldarg_1);
            LoadCallee(instruction.A);
            LoadPushedArguments(instruction.B);
            CallMethod(typeof(GlulxMachine), nameof(GlulxMachine.TailCallFromCompiled));
            il.Emit(OpCodes.Ret);
        }

        private void LoadCallee(Operand address)
        {
            if (address.Kind == OperandKind.Constant && FindFixedFunction(address.Value) is Function callee)
            {
                LoadConstant(nameof(CompiledCode.Functions), functions, callee);

                return;
            }

            // The machine has to be below the address
            Load(address);
            il.Emit(OpCodes.Stloc, valueVariable);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, valueVariable);
            CallMethod(typeof(GlulxMachine), nameof(GlulxMachine.FindFunction));
        }

        private Function? FindFixedFunction(uint address)
        {
            try
            {
                Function callee = game.GetFunction(memory, address);

                return callee.Id != 0 ? callee : null;
            }
            catch (GlulxException)
            {
                return null;
            }
        }

        /// <summary>Puts arguments from the stack in their place, and loads their number.</summary>
        private void LoadPushedArguments(Operand count)
        {
            const uint MaxDirect = 16;

            if (count.Kind == OperandKind.Constant && count.Value <= MaxDirect)
            {
                for (int i = 0; i < count.Value; i++)
                {
                    LoadArgument(i, new Operand(OperandKind.Stack, 0));
                }

                LoadNumber(count.Value);

                return;
            }

            Load(count);
            WritePushed();
            il.Emit(OpCodes.Stloc, valueVariable);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, valueVariable);
            CallMethod(typeof(GlulxMachine), nameof(GlulxMachine.PopArguments));
            il.Emit(OpCodes.Ldloc, valueVariable);
        }

        private void LoadArgument(int index, Operand operand)
        {
            LoadField(ArgumentsField);
            LoadNumber((uint)index);
            Load(operand);
            il.Emit(OpCodes.Stelem_I4);
        }

        // ---- operands ----

        /// <summary>Puts the value of an operand on .NET's stack.</summary>
        private void Load(Operand operand)
        {
            switch (operand.Kind)
            {
                case OperandKind.Constant:
                    LoadNumber(operand.Value);
                    break;

                case OperandKind.Local when FindVariable(operand) is int index:
                    il.Emit(OpCodes.Ldloc, variables[index]!);
                    break;

                case OperandKind.Local:
                    LoadLocalAddress(operand.Value);
                    il.Emit(OpCodes.Ldind_U4);
                    il.Emit(OpCodes.Call, ReverseMethod);
                    break;

                case OperandKind.Memory when (ulong)operand.Value + WordSize <= game.RamStart:
                    LoadNumber(memory.ReadWord(operand.Value));
                    break;

                case OperandKind.Memory:
                    il.Emit(OpCodes.Ldloc, memoryVariable);
                    LoadNumber(operand.Value);
                    CallMethod(typeof(GlulxMemory), IsAlwaysThere(operand.Value) ? nameof(GlulxMemory.ReadWordUnchecked) : nameof(GlulxMemory.ReadWord));
                    break;

                case OperandKind.Stack when pushed.Count > 0:
                    LocalBuilder last = pushed[^1];

                    pushed.RemoveAt(pushed.Count - 1);
                    il.Emit(OpCodes.Ldloc, last);
                    break;

                case OperandKind.Stack:
                    CallMachine(nameof(GlulxMachine.Pop));
                    break;
            }
        }

        private void Store(Operand operand, Action load)
        {
            switch (operand.Kind)
            {
                case OperandKind.Local when FindVariable(operand) is int index:
                    load();
                    il.Emit(OpCodes.Stloc, variables[index]!);
                    break;

                case OperandKind.Local:
                    LoadLocalAddress(operand.Value);
                    load();
                    il.Emit(OpCodes.Call, ReverseMethod);
                    il.Emit(OpCodes.Stind_I4);
                    break;

                case OperandKind.Memory:
                    bool isChecked = operand.Value < game.RamStart || !IsAlwaysThere(operand.Value);

                    il.Emit(OpCodes.Ldloc, memoryVariable);
                    LoadNumber(operand.Value);
                    load();
                    CallMethod(typeof(GlulxMemory), isChecked ? nameof(GlulxMemory.WriteWord) : nameof(GlulxMemory.WriteWordUnchecked));
                    break;

                case OperandKind.Stack:
                    load();

                    LocalBuilder variable = GetPushedVariable(pushed.Count);

                    il.Emit(OpCodes.Stloc, variable);
                    pushed.Add(variable);
                    break;

                default:
                    load();
                    il.Emit(OpCodes.Pop);
                    break;
            }
        }

        private bool IsAlwaysThere(uint address) => (ulong)address + WordSize <= game.MemoryEnd;

        private void StoreCalculated(Instruction instruction, OpCode opcode) => Store(instruction.C, () =>
        {
            Load(instruction.A);
            Load(instruction.B);
            il.Emit(opcode);
        });

        private void StoreConverted(Instruction instruction, OpCode opcode) => Store(instruction.B, () =>
        {
            Load(instruction.A);
            il.Emit(opcode);
        });

        private void StoreByMethod(Instruction instruction, string name) => Store(instruction.C, () =>
        {
            Load(instruction.A);
            Load(instruction.B);
            CallMethod(typeof(GlulxMachine), name);
        });

        private void Copy(Instruction instruction, string read, string write, OpCode shorten)
        {
            void LoadShort()
            {
                if (instruction.A.Kind == OperandKind.Memory)
                {
                    il.Emit(OpCodes.Ldloc, memoryVariable);
                    LoadNumber(instruction.A.Value);
                    CallMethod(typeof(GlulxMemory), read);
                }
                else
                {
                    Load(instruction.A);
                    il.Emit(shorten);
                }
            }

            if (instruction.B.Kind == OperandKind.Memory)
            {
                il.Emit(OpCodes.Ldloc, memoryVariable);
                LoadNumber(instruction.B.Value);
                LoadShort();
                CallMethod(typeof(GlulxMemory), write);
            }
            else
            {
                Store(instruction.B, LoadShort);
            }
        }

        private void ReadArray(Instruction instruction, uint size, string name)
        {
            il.Emit(OpCodes.Ldloc, memoryVariable);
            LoadArrayAddress(instruction, size);
            CallMethod(typeof(GlulxMemory), name);
        }

        private void WriteArray(Instruction instruction, uint size, string name, OpCode? shorten)
        {
            il.Emit(OpCodes.Ldloc, memoryVariable);
            LoadArrayAddress(instruction, size);
            Load(instruction.C);

            if (shorten is OpCode opcode)
            {
                il.Emit(opcode);
            }

            CallMethod(typeof(GlulxMemory), name);
        }

        private void LoadArrayAddress(Instruction instruction, uint size)
        {
            Load(instruction.A);

            if (instruction.B.Kind == OperandKind.Constant)
            {
                LoadNumber(size * instruction.B.Value);
            }
            else
            {
                Load(instruction.B);

                if (size > 1)
                {
                    LoadNumber(size);
                    il.Emit(OpCodes.Mul);
                }
            }

            il.Emit(OpCodes.Add);
        }

        // ---- variables and the stack ----

        /// <summary>Pushes what's still in variables on the machine's stack.</summary>
        private void WritePushed()
        {
            foreach (LocalBuilder value in pushed)
            {
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc, value);
                CallMethod(typeof(GlulxMachine), nameof(GlulxMachine.Push));
            }

            pushed.Clear();
        }

        private LocalBuilder GetPushedVariable(int depth)
        {
            while (pushedVariables.Count <= depth)
            {
                pushedVariables.Add(il.DeclareLocal(typeof(uint)));
            }

            return pushedVariables[depth];
        }

        private void ForEachVariable(UInt128 set, Action<int> generate)
        {
            for (int i = 0; i < MaxVariables; i++)
            {
                if (variables[i] != null && (set & (UInt128.One << i)) != 0)
                {
                    generate(i);
                }
            }
        }

        private void ReadVariable(int index)
        {
            // One that isn't there is only used by code that fails
            if ((uint)index * WordSize + WordSize > localsSize)
            {
                return;
            }

            LoadLocalAddress((uint)index * WordSize);
            il.Emit(OpCodes.Ldind_U4);
            il.Emit(OpCodes.Call, ReverseMethod);
            il.Emit(OpCodes.Stloc, variables[index]!);
        }

        private void WriteVariable(int index)
        {
            LoadLocalAddress((uint)index * WordSize);
            il.Emit(OpCodes.Ldloc, variables[index]!);
            il.Emit(OpCodes.Call, ReverseMethod);
            il.Emit(OpCodes.Stind_I4);
        }

        private void LoadLocalAddress(uint offset)
        {
            il.Emit(OpCodes.Ldloc, localsVariable);

            if (offset > 0)
            {
                LoadNumber(offset);
                il.Emit(OpCodes.Add);
            }
        }

        private void LoadNumber(uint value) => il.Emit(OpCodes.Ldc_I4, (int)value);

        private void LoadField(FieldInfo field)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, field);
        }

        /// <summary>Loads an object that the code refers to.</summary>
        private void LoadConstant<T>(string property, List<T> constants, T constant)
        {
            int index = constants.IndexOf(constant);

            if (index < 0)
            {
                index = constants.Count;
                constants.Add(constant);
            }

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(CompiledCode).GetProperty(property)!.GetMethod!);
            LoadNumber((uint)index);
            il.Emit(OpCodes.Ldelem_Ref);
        }

        private void CallMachine(string name)
        {
            il.Emit(OpCodes.Ldarg_1);
            CallMethod(typeof(GlulxMachine), name);
        }

        private void CallMethod(Type type, string name) => il.Emit(OpCodes.Call, type.GetMethod(name, AnyMember)!);

        private class Block
        {
            public Block(uint address, Label label)
            {
                Address = address;
                Label = label;
            }

            public uint Address { get; }

            public Label Label { get; }

            /// <summary>Set if the machine can start here.</summary>
            public Label? EntryLabel { get; set; }

            /// <summary>Whether a branch goes here.</summary>
            public bool IsTarget { get; set; }

            /// <summary>Whether code before it goes on here.</summary>
            public bool HasPrevious { get; set; }

            /// <summary>Whether it starts with the result of a call pushed, in a variable.</summary>
            public bool TakesResult { get; set; }

            /// <summary>None if this can't be compiled.</summary>
            public List<Instruction> Instructions { get; } = [];

            /// <summary>The variables that can be different from what's on the machine's stack.</summary>
            public UInt128 Changed { get; set; }
        }
    }
}
