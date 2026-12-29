namespace GLR
{
    /// <summary>The instructions of Glulx 3.1.3, with the numbers they have in a story.</summary>
    internal enum Opcode : ushort
    {
        Nop = 0x00,

        Add = 0x10,
        Sub = 0x11,
        Mul = 0x12,
        Div = 0x13,
        Mod = 0x14,
        Neg = 0x15,
        BitAnd = 0x18,
        BitOr = 0x19,
        BitXor = 0x1A,
        BitNot = 0x1B,
        ShiftL = 0x1C,
        SShiftR = 0x1D,
        UShiftR = 0x1E,

        Jump = 0x20,
        Jz = 0x22,
        Jnz = 0x23,
        Jeq = 0x24,
        Jne = 0x25,
        Jlt = 0x26,
        Jge = 0x27,
        Jgt = 0x28,
        Jle = 0x29,
        JltU = 0x2A,
        JgeU = 0x2B,
        JgtU = 0x2C,
        JleU = 0x2D,

        Call = 0x30,
        Return = 0x31,
        Catch = 0x32,
        Throw = 0x33,
        TailCall = 0x34,

        Copy = 0x40,
        CopyS = 0x41,
        CopyB = 0x42,
        SexS = 0x44,
        SexB = 0x45,
        ALoad = 0x48,
        ALoadS = 0x49,
        ALoadB = 0x4A,
        ALoadBit = 0x4B,
        AStore = 0x4C,
        AStoreS = 0x4D,
        AStoreB = 0x4E,
        AStoreBit = 0x4F,

        StkCount = 0x50,
        StkPeek = 0x51,
        StkSwap = 0x52,
        StkRoll = 0x53,
        StkCopy = 0x54,

        StreamChar = 0x70,
        StreamNum = 0x71,
        StreamStr = 0x72,
        StreamUniChar = 0x73,

        Gestalt = 0x100,
        DebugTrap = 0x101,
        GetMemSize = 0x102,
        SetMemSize = 0x103,
        JumpAbs = 0x104,
        Random = 0x110,
        SetRandom = 0x111,

        Quit = 0x120,
        Verify = 0x121,
        Restart = 0x122,
        Save = 0x123,
        Restore = 0x124,
        SaveUndo = 0x125,
        RestoreUndo = 0x126,
        Protect = 0x127,
        HasUndo = 0x128,
        DiscardUndo = 0x129,

        Glk = 0x130,
        GetStringTbl = 0x140,
        SetStringTbl = 0x141,
        GetIOSys = 0x148,
        SetIOSys = 0x149,

        LinearSearch = 0x150,
        BinarySearch = 0x151,
        LinkedSearch = 0x152,

        CallF = 0x160,
        CallFI = 0x161,
        CallFII = 0x162,
        CallFIII = 0x163,

        MZero = 0x170,
        MCopy = 0x171,
        MAlloc = 0x178,
        MFree = 0x179,
        AccelFunc = 0x180,
        AccelParam = 0x181,

        NumToF = 0x190,
        FToNumZ = 0x191,
        FToNumN = 0x192,
        Ceil = 0x198,
        Floor = 0x199,
        FAdd = 0x1A0,
        FSub = 0x1A1,
        FMul = 0x1A2,
        FDiv = 0x1A3,
        FMod = 0x1A4,
        Sqrt = 0x1A8,
        Exp = 0x1A9,
        Log = 0x1AA,
        Pow = 0x1AB,
        Sin = 0x1B0,
        Cos = 0x1B1,
        Tan = 0x1B2,
        ASin = 0x1B3,
        ACos = 0x1B4,
        ATan = 0x1B5,
        ATan2 = 0x1B6,
        JFEq = 0x1C0,
        JFNe = 0x1C1,
        JFLt = 0x1C2,
        JFLe = 0x1C3,
        JFGt = 0x1C4,
        JFGe = 0x1C5,
        JIsNan = 0x1C8,
        JIsInf = 0x1C9,

        NumToD = 0x200,
        DToNumZ = 0x201,
        DToNumN = 0x202,
        FToD = 0x203,
        DToF = 0x204,
        DCeil = 0x208,
        DFloor = 0x209,
        DAdd = 0x210,
        DSub = 0x211,
        DMul = 0x212,
        DDiv = 0x213,
        DModR = 0x214,
        DModQ = 0x215,
        DSqrt = 0x218,
        DExp = 0x219,
        DLog = 0x21A,
        DPow = 0x21B,
        DSin = 0x220,
        DCos = 0x221,
        DTan = 0x222,
        DASin = 0x223,
        DACos = 0x224,
        DATan = 0x225,
        DATan2 = 0x226,
        JDEq = 0x230,
        JDNe = 0x231,
        JDLt = 0x232,
        JDLe = 0x233,
        JDGt = 0x234,
        JDGe = 0x235,
        JDIsNan = 0x238,
        JDIsInf = 0x239,
    }

    internal static class Opcodes
    {
        /// <summary>
        /// The operands of each instruction: L is loaded, S is stored to, and B is loaded and says where to branch to. Always the last one.
        /// </summary>
        private static readonly Dictionary<Opcode, string> OperandTypes = MakeOperandTypes();

        /// <summary>The operands of an instruction, or null if there's no such instruction.</summary>
        public static string? FindOperands(uint opcode) =>
            opcode <= ushort.MaxValue ? OperandTypes.GetValueOrDefault((Opcode)opcode) : null;

        private static Dictionary<Opcode, string> MakeOperandTypes()
        {
            Dictionary<Opcode, string> types = [];

            void Add(string operands, params ReadOnlySpan<Opcode> opcodes)
            {
                foreach (Opcode opcode in opcodes)
                {
                    types.Add(opcode, operands);
                }
            }

            Add("", Opcode.Nop, Opcode.StkSwap, Opcode.Quit, Opcode.Restart, Opcode.DiscardUndo);

            Add("L", Opcode.Return, Opcode.StkCopy, Opcode.StreamChar, Opcode.StreamNum, Opcode.StreamStr, Opcode.StreamUniChar,
                Opcode.DebugTrap, Opcode.JumpAbs, Opcode.SetRandom, Opcode.SetStringTbl, Opcode.MFree);

            Add("S", Opcode.StkCount, Opcode.GetMemSize, Opcode.Verify, Opcode.SaveUndo, Opcode.RestoreUndo, Opcode.HasUndo,
                Opcode.GetStringTbl);

            Add("SS", Opcode.GetIOSys);

            Add("LL", Opcode.Throw, Opcode.TailCall, Opcode.StkRoll, Opcode.Protect, Opcode.SetIOSys, Opcode.MZero, Opcode.AccelFunc,
                Opcode.AccelParam);

            Add("LLL", Opcode.AStore, Opcode.AStoreS, Opcode.AStoreB, Opcode.AStoreBit, Opcode.MCopy);

            Add("LS", Opcode.Neg, Opcode.BitNot, Opcode.Copy, Opcode.CopyS, Opcode.CopyB, Opcode.SexS, Opcode.SexB, Opcode.StkPeek,
                Opcode.SetMemSize, Opcode.Random, Opcode.Save, Opcode.Restore, Opcode.CallF, Opcode.MAlloc, Opcode.NumToF, Opcode.FToNumZ,
                Opcode.FToNumN, Opcode.Ceil, Opcode.Floor, Opcode.Sqrt, Opcode.Exp, Opcode.Log, Opcode.Sin, Opcode.Cos, Opcode.Tan,
                Opcode.ASin, Opcode.ACos, Opcode.ATan);

            Add("LLS", Opcode.Add, Opcode.Sub, Opcode.Mul, Opcode.Div, Opcode.Mod, Opcode.BitAnd, Opcode.BitOr, Opcode.BitXor,
                Opcode.ShiftL, Opcode.SShiftR, Opcode.UShiftR, Opcode.Call, Opcode.ALoad, Opcode.ALoadS, Opcode.ALoadB, Opcode.ALoadBit,
                Opcode.Gestalt, Opcode.Glk, Opcode.CallFI, Opcode.FAdd, Opcode.FSub, Opcode.FMul, Opcode.FDiv, Opcode.Pow, Opcode.ATan2,
                Opcode.DToNumZ, Opcode.DToNumN, Opcode.DToF);

            Add("LLLS", Opcode.CallFII);
            Add("LLLLS", Opcode.CallFIII);
            Add("LLLLLLS", Opcode.LinkedSearch);
            Add("LLLLLLLS", Opcode.LinearSearch, Opcode.BinarySearch);

            Add("LSS", Opcode.NumToD, Opcode.FToD);

            Add("LLSS", Opcode.FMod, Opcode.DCeil, Opcode.DFloor, Opcode.DSqrt, Opcode.DExp, Opcode.DLog, Opcode.DSin, Opcode.DCos,
                Opcode.DTan, Opcode.DASin, Opcode.DACos, Opcode.DATan);

            Add("LLLLSS", Opcode.DAdd, Opcode.DSub, Opcode.DMul, Opcode.DDiv, Opcode.DModR, Opcode.DModQ, Opcode.DPow, Opcode.DATan2);

            Add("B", Opcode.Jump);
            Add("SB", Opcode.Catch);
            Add("LB", Opcode.Jz, Opcode.Jnz, Opcode.JIsNan, Opcode.JIsInf);

            Add("LLB", Opcode.Jeq, Opcode.Jne, Opcode.Jlt, Opcode.Jge, Opcode.Jgt, Opcode.Jle, Opcode.JltU, Opcode.JgeU, Opcode.JgtU,
                Opcode.JleU, Opcode.JFLt, Opcode.JFLe, Opcode.JFGt, Opcode.JFGe, Opcode.JDIsNan, Opcode.JDIsInf);

            Add("LLLB", Opcode.JFEq, Opcode.JFNe);
            Add("LLLLB", Opcode.JDLt, Opcode.JDLe, Opcode.JDGt, Opcode.JDGe);
            Add("LLLLLLB", Opcode.JDEq, Opcode.JDNe);

            return types;
        }
    }
}
