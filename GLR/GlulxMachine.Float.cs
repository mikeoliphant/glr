namespace GLR
{
    public partial class GlulxMachine
    {
        private const uint SignBit = 0x80000000;

        /// <summary>Runs an instruction for floating-point numbers.</summary>
        /// <returns>The next one.</returns>
        private Instruction? ExecuteFloat(Instruction instruction)
        {
            Operand[] operands = instruction.Operands;

            switch (instruction.Opcode)
            {
                case Opcode.NumToF:
                    StoreFloat(instruction.B, (int)Load(instruction.A));
                    break;

                case Opcode.FToNumZ:
                    Store(instruction.B, ToInteger(LoadFloat(instruction.A), isRounded: false));
                    break;

                case Opcode.FToNumN:
                    Store(instruction.B, ToInteger(LoadFloat(instruction.A), isRounded: true));
                    break;

                case Opcode.Ceil or Opcode.Floor or (>= Opcode.Sqrt and <= Opcode.Log) or (>= Opcode.Sin and <= Opcode.ATan):
                    StoreFloat(instruction.B, Calculate(instruction.Opcode, LoadFloat(instruction.A)));
                    break;

                case (>= Opcode.FAdd and <= Opcode.FDiv) or Opcode.Pow or Opcode.ATan2:
                {
                    float a = LoadFloat(instruction.A);
                    float b = LoadFloat(instruction.B);

                    StoreFloat(instruction.C, Calculate(instruction.Opcode, a, b));
                    break;
                }

                case Opcode.FMod:
                {
                    float a = LoadFloat(instruction.A);
                    float b = LoadFloat(instruction.B);
                    float remainder = a % b;
                    float quotient = (a - remainder) / b;

                    if (quotient == 0)
                    {
                        quotient = float.IsNegative(a) != float.IsNegative(b) ? -0f : 0f;
                    }

                    StoreFloat(instruction.C, remainder);
                    StoreFloat(operands[3], quotient);
                    break;
                }

                case Opcode.JIsNan or Opcode.JIsInf:
                {
                    float a = LoadFloat(instruction.A);

                    return BranchIf(instruction, instruction.Opcode == Opcode.JIsNan ? float.IsNaN(a) : float.IsInfinity(a));
                }

                case >= Opcode.JFLt and <= Opcode.JFGe:
                {
                    float a = LoadFloat(instruction.A);
                    float b = LoadFloat(instruction.B);

                    return BranchIf(instruction, instruction.Opcode switch
                    {
                        Opcode.JFLt => a < b,
                        Opcode.JFLe => a <= b,
                        Opcode.JFGt => a > b,
                        _ => a >= b,
                    });
                }

                case Opcode.JFEq or Opcode.JFNe:
                {
                    float a = LoadFloat(instruction.A);
                    float b = LoadFloat(instruction.B);
                    float difference = LoadFloat(instruction.C);

                    // The infinities first, as the difference between two of them isn't a number
                    bool isEqual = !float.IsNaN(difference) &&
                        (float.IsInfinity(a) && float.IsInfinity(b) ? a == b : MathF.Abs(a - b) <= MathF.Abs(difference));

                    return BranchIf(instruction, isEqual == (instruction.Opcode == Opcode.JFEq));
                }

                case Opcode.NumToD:
                    StoreDouble(instruction, 1, (int)Load(instruction.A));
                    break;

                case Opcode.FToD:
                    StoreDouble(instruction, 1, LoadFloat(instruction.A));
                    break;

                case Opcode.DToF:
                    StoreFloat(instruction.C, (float)LoadDouble(instruction, 0));
                    break;

                case Opcode.DToNumZ:
                    Store(instruction.C, ToInteger(LoadDouble(instruction, 0), isRounded: false));
                    break;

                case Opcode.DToNumN:
                    Store(instruction.C, ToInteger(LoadDouble(instruction, 0), isRounded: true));
                    break;

                case Opcode.DCeil or Opcode.DFloor or (>= Opcode.DSqrt and <= Opcode.DLog) or (>= Opcode.DSin and <= Opcode.DATan):
                    StoreDouble(instruction, 2, Calculate(instruction.Opcode, LoadDouble(instruction, 0)));
                    break;

                case (>= Opcode.DAdd and <= Opcode.DModQ) or Opcode.DPow or Opcode.DATan2:
                {
                    double a = LoadDouble(instruction, 0);
                    double b = LoadDouble(instruction, 2);

                    StoreDouble(instruction, 4, Calculate(instruction.Opcode, a, b));
                    break;
                }

                case Opcode.JDIsNan or Opcode.JDIsInf:
                {
                    double a = LoadDouble(instruction, 0);

                    return BranchIf(instruction, instruction.Opcode == Opcode.JDIsNan ? double.IsNaN(a) : double.IsInfinity(a));
                }

                case >= Opcode.JDLt and <= Opcode.JDGe:
                {
                    double a = LoadDouble(instruction, 0);
                    double b = LoadDouble(instruction, 2);

                    return BranchIf(instruction, instruction.Opcode switch
                    {
                        Opcode.JDLt => a < b,
                        Opcode.JDLe => a <= b,
                        Opcode.JDGt => a > b,
                        _ => a >= b,
                    });
                }

                case Opcode.JDEq or Opcode.JDNe:
                {
                    double a = LoadDouble(instruction, 0);
                    double b = LoadDouble(instruction, 2);
                    double difference = LoadDouble(instruction, 4);

                    bool isEqual = !double.IsNaN(difference) &&
                        (double.IsInfinity(a) && double.IsInfinity(b) ? a == b : Math.Abs(a - b) <= Math.Abs(difference));

                    return BranchIf(instruction, isEqual == (instruction.Opcode == Opcode.JDEq));
                }

                default:
                    throw new GlulxException($"The instruction {instruction.Opcode} is missing.");
            }

            return instruction.GetNext(Game, memory);
        }

        /// <summary>Loads the last operand, and branches there or goes on with the next instruction.</summary>
        private Instruction? BranchIf(Instruction instruction, bool isTrue)
        {
            Operand operand = instruction.Operands[^1];
            uint offset = Load(operand);

            return isTrue ? Branch(instruction, operand, offset) : instruction.GetNext(Game, memory);
        }

        private float LoadFloat(Operand operand) => BitConverter.UInt32BitsToSingle(Load(operand));

        private void StoreFloat(Operand operand, float value) => Store(operand, BitConverter.SingleToUInt32Bits(value));

        /// <summary>Loads a double from two operands, the high half first.</summary>
        private double LoadDouble(Instruction instruction, int first)
        {
            uint high = Load(instruction.Operands[first]);
            uint low = Load(instruction.Operands[first + 1]);

            return BitConverter.UInt64BitsToDouble(((ulong)high << 32) | low);
        }

        /// <summary>Stores a double to two operands, the low half first.</summary>
        private void StoreDouble(Instruction instruction, int first, double value)
        {
            ulong bits = BitConverter.DoubleToUInt64Bits(value);

            Store(instruction.Operands[first], (uint)bits);
            Store(instruction.Operands[first + 1], (uint)(bits >> 32));
        }

        private static float Calculate(Opcode opcode, float value) => opcode switch
        {
            Opcode.Ceil => MathF.Ceiling(value),
            Opcode.Floor => MathF.Floor(value),
            Opcode.Sqrt => MathF.Sqrt(value),
            Opcode.Exp => MathF.Exp(value),
            Opcode.Log => MathF.Log(value),
            Opcode.Sin => MathF.Sin(value),
            Opcode.Cos => MathF.Cos(value),
            Opcode.Tan => MathF.Tan(value),
            Opcode.ASin => MathF.Asin(value),
            Opcode.ACos => MathF.Acos(value),
            _ => MathF.Atan(value),
        };

        private static float Calculate(Opcode opcode, float a, float b) => opcode switch
        {
            Opcode.FAdd => a + b,
            Opcode.FSub => a - b,
            Opcode.FMul => a * b,
            Opcode.FDiv => a / b,
            Opcode.Pow => (float)Power(a, b, MathF.Pow(a, b)),
            _ => MathF.Atan2(a, b),
        };

        private static double Calculate(Opcode opcode, double value) => opcode switch
        {
            Opcode.DCeil => Math.Ceiling(value),
            Opcode.DFloor => Math.Floor(value),
            Opcode.DSqrt => Math.Sqrt(value),
            Opcode.DExp => Math.Exp(value),
            Opcode.DLog => Math.Log(value),
            Opcode.DSin => Math.Sin(value),
            Opcode.DCos => Math.Cos(value),
            Opcode.DTan => Math.Tan(value),
            Opcode.DASin => Math.Asin(value),
            Opcode.DACos => Math.Acos(value),
            _ => Math.Atan(value),
        };

        private static double Calculate(Opcode opcode, double a, double b)
        {
            switch (opcode)
            {
                case Opcode.DAdd:
                    return a + b;

                case Opcode.DSub:
                    return a - b;

                case Opcode.DMul:
                    return a * b;

                case Opcode.DDiv:
                    return a / b;

                case Opcode.DModR:
                    return a % b;

                case Opcode.DModQ:
                    double quotient = (a - a % b) / b;

                    return quotient != 0 ? quotient : double.IsNegative(a) != double.IsNegative(b) ? -0.0 : 0.0;

                case Opcode.DPow:
                    return Power(a, b, Math.Pow(a, b));

                default:
                    return Math.Atan2(a, b);
            }
        }

        /// <summary>
        /// Corrects the result of a power where C libraries, which .NET uses, differ from each other and from the specification.
        /// </summary>
        private static double Power(double a, double b, double result)
        {
            if (a == 1 || b == 0)
            {
                return 1;
            }

            // A half of the smallest number there is: rounded to even, that's zero
            const double SmallestExponent = -1074;

            return a == 2 && b == SmallestExponent - 1 ? 0 : result;
        }

        /// <summary>The integer for a number. For one that's too large, infinite or not a number, it's the largest or smallest one.</summary>
        private static uint ToInteger(double value, bool isRounded)
        {
            if (double.IsNaN(value) || Math.Abs(value) > int.MaxValue)
            {
                return double.IsNegative(value) ? SignBit : int.MaxValue;
            }

            return (uint)(int)(isRounded ? Math.Round(value, MidpointRounding.AwayFromZero) : Math.Truncate(value));
        }
    }
}
