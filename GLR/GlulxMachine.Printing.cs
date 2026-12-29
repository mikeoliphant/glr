using System.Globalization;
using System.Text;

namespace GLR
{
    public partial class GlulxMachine
    {
        private IOSystem ioSystem;
        private uint ioRock;
        private uint stringTable;

        private enum StringKind : byte
        {
            /// <summary>One that starts here, with its kind first.</summary>
            New = 0,

            Plain = 0xE0,
            Compressed = 0xE1,
            Uni = 0xE2,
        }

        /// <summary>
        /// The text of a string in memory, without printing it. Null if it isn't a string, or if a function of the game prints a part of it.
        /// </summary>
        public string? ReadString(uint address)
        {
            StringBuilder text = new();

            try
            {
                return ReadString(address, text, depth: 0) ? text.ToString() : null;
            }
            catch (GlulxException)
            {
                // it led out of memory
                return null;
            }
        }

        /// <returns>Whether all of it could be read.</returns>
        private bool ReadString(uint address, StringBuilder text, int depth)
        {
            // a string can have others in it
            const int MaxDepth = 10;

            if (depth > MaxDepth)
            {
                return false;
            }

            switch ((StringKind)memory.ReadByte(address))
            {
                case StringKind.Plain:
                    ReadCharacters(address + 1, isUni: false, text);

                    return true;

                case StringKind.Uni:
                    ReadCharacters(address + 4, isUni: true, text);

                    return true;

                case StringKind.Compressed when stringTable != 0:
                    return ReadCompressed(address + 1, text, depth);

                default:
                    return false;
            }
        }

        private bool ReadCompressed(uint address, StringBuilder text, int depth)
        {
            StringNode root = Game.GetStringRoot(memory, stringTable);
            StringNode node = root;

            for (int bit = 0; ; bit++)
            {
                switch (node.Type)
                {
                    case StringNode.Branch:
                        node = node.GetChild(memory, (memory.ReadByte(address + (uint)(bit / 8)) >> (bit % 8)) & 1);
                        continue;

                    case StringNode.End:
                        return true;

                    case StringNode.Character or StringNode.UniCharacter:
                        GlkWindow.Append(text, node.Value);
                        break;

                    case StringNode.Characters or StringNode.UniCharacters:
                        ReadCharacters(node.Content, node.Type == StringNode.UniCharacters, text);
                        break;

                    default:
                        if (!ReadString(FindReferenced(node), text, depth + 1))
                        {
                            return false;
                        }

                        break;
                }

                // this one didn't take a bit
                node = root;
                bit--;
            }
        }

        private void ReadCharacters(uint address, bool isUni, StringBuilder text)
        {
            uint size = isUni ? 4u : 1;

            for (; (isUni ? memory.ReadWord(address) : memory.ReadByte(address)) is uint character and not 0; address += size)
            {
                GlkWindow.Append(text, character);
            }
        }

        /// <returns>The next instruction.</returns>
        private Instruction? PrintCharacter(uint character, Instruction instruction)
        {
            switch (ioSystem)
            {
                case IOSystem.Glk:
                    Glk.PutCharacter(character);
                    break;

                case IOSystem.Filter:
                    PushStub(default, instruction);

                    return CallFilter(character);
            }

            return instruction.GetNext(Game, memory);
        }

        private Instruction? CallFilter(uint character)
        {
            arguments[0] = character;

            return CallAfterStub(ioRock, 1);
        }

        /// <param name="position">The first digit to print, if this goes on after the filter function returned.</param>
        /// <param name="instruction">The instruction that prints, or null if this goes on.</param>
        /// <returns>The next instruction.</returns>
        private Instruction? PrintNumber(int number, int position, Instruction? instruction)
        {
            string digits = number.ToString(CultureInfo.InvariantCulture);

            switch (ioSystem)
            {
                case IOSystem.Glk:
                    foreach (char digit in digits.AsSpan(position))
                    {
                        Glk.PutCharacter(digit);
                    }

                    break;

                case IOSystem.Filter when position < digits.Length:
                    if (instruction != null)
                    {
                        PushStub(new Operand((OperandKind)ResumeAfterString, 0), instruction);
                    }

                    PushStub(ResumeNumber, (uint)position + 1, (uint)number);

                    return CallFilter(digits[position]);
            }

            return instruction != null ? instruction.GetNext(Game, memory) : EndString().Next;
        }

        /// <summary>
        /// Prints a string. It can call functions of the game, and then goes on when they return: that's kept on the stack, as in the
        /// specification.
        /// </summary>
        /// <param name="kind">What's at the address, if this goes on in the middle of a string.</param>
        /// <param name="bit">The bit to go on with, in a compressed string.</param>
        /// <param name="instruction">The instruction that prints, or null if this goes on.</param>
        /// <returns>The next instruction.</returns>
        private Instruction? PrintString(uint address, StringKind kind, int bit, Instruction? instruction)
        {
            // Whether there's a call stub on the stack that says where to go on after the string
            bool hasStub = instruction == null;

            void PushEnd()
            {
                if (!hasStub)
                {
                    PushStub(new Operand((OperandKind)ResumeAfterString, 0), instruction!);
                    hasStub = true;
                }
            }

            while (true)
            {
                if (kind == StringKind.New)
                {
                    kind = (StringKind)memory.ReadByte(address);

                    // Unicode strings are padded
                    address += kind == StringKind.Uni ? 4u : 1;
                    bit = 0;
                }

                switch (kind)
                {
                    case StringKind.Plain or StringKind.Uni when ioSystem == IOSystem.Filter:
                    {
                        bool isUni = kind == StringKind.Uni;
                        uint character = isUni ? memory.ReadWord(address) : memory.ReadByte(address);

                        if (character != 0)
                        {
                            PushEnd();
                            PushStub(isUni ? ResumeUniString : ResumeString, 0, address + (isUni ? 4u : 1));

                            return CallFilter(character);
                        }

                        break;
                    }

                    case StringKind.Plain or StringKind.Uni:
                        PrintCharacters(address, kind == StringKind.Uni);
                        break;

                    case StringKind.Compressed:
                        StringNode node = PrintCompressed(ref address, ref bit);

                        if (node.Type == StringNode.End)
                        {
                            break;
                        }

                        PushEnd();
                        PushStub(ResumeCompressedString, (uint)bit, address);

                        // Then it's something that can't be printed at once
                        switch (node.Type)
                        {
                            case StringNode.Character or StringNode.UniCharacter:
                                return CallFilter(node.Value);

                            case StringNode.Characters:
                                address = node.Content;
                                kind = StringKind.Plain;
                                continue;

                            case StringNode.UniCharacters:
                                address = node.Content;
                                kind = StringKind.Uni;
                                continue;
                        }

                        address = FindReferenced(node);

                        if (memory.ReadByte(address) >= (byte)StringKind.Plain)
                        {
                            kind = StringKind.New;
                            continue;
                        }

                        return CallAfterStub(address, LoadArguments(node));

                    default:
                        throw new GlulxException($"Printing something that isn't a string: 0x{address - 1:X}.");
                }

                if (!hasStub)
                {
                    return instruction!.GetNext(Game, memory);
                }

                (bool isOver, Instruction? next, address, bit) = EndString();

                if (isOver)
                {
                    return next;
                }

                kind = StringKind.Compressed;
            }
        }

        /// <summary>Prints characters up to a zero.</summary>
        private void PrintCharacters(uint address, bool isUni)
        {
            if (ioSystem != IOSystem.Glk)
            {
                return;
            }

            uint size = isUni ? 4u : 1;

            while (true)
            {
                uint character = isUni ? memory.ReadWord(address) : memory.ReadByte(address);

                if (character == 0)
                {
                    return;
                }

                Glk.PutCharacter(character);
                address += size;
            }
        }

        /// <summary>
        /// Prints a compressed string, up to its end or something that needs a function or another string. The address and bit are
        /// then those after it.
        /// </summary>
        private StringNode PrintCompressed(ref uint address, ref int bit)
        {
            if (stringTable == 0)
            {
                throw new GlulxException("There's no table for compressed strings.");
            }

            StringNode root = Game.GetStringRoot(memory, stringTable);
            StringNode node = root;

            // Only read when there's a bit needed from it, as the string can end with memory
            int bits = node.Type == StringNode.Branch ? memory.ReadByte(address) >> bit : 0;

            while (true)
            {
                while (node.Type == StringNode.Branch)
                {
                    if (bit == 8)
                    {
                        bit = 0;
                        address++;
                        bits = memory.ReadByte(address);
                    }

                    node = node.GetChild(memory, bits & 1);
                    bits >>= 1;
                    bit++;
                }

                bool isCharacters = node.Type is StringNode.Character or StringNode.UniCharacter or StringNode.Characters or
                    StringNode.UniCharacters;

                if (!isCharacters || ioSystem == IOSystem.Filter)
                {
                    break;
                }

                if (ioSystem == IOSystem.Glk)
                {
                    if (node.Type is StringNode.Character or StringNode.UniCharacter)
                    {
                        Glk.PutCharacter(node.Value);
                    }
                    else
                    {
                        PrintCharacters(node.Content, node.Type == StringNode.UniCharacters);
                    }
                }

                node = root;
            }

            // On the stack, a bit is from 0 to 7
            if (bit == 8)
            {
                bit = 0;
                address++;
            }

            return node;
        }

        private uint FindReferenced(StringNode node)
        {
            uint address = node.Type is StringNode.DoubleReference or StringNode.DoubleReferenceWithArguments
                ? memory.ReadWord(node.Value)
                : node.Value;

            return address;
        }

        /// <summary>Puts the arguments for a function that is called from a string in <see cref="arguments"/>.</summary>
        /// <returns>How many there are.</returns>
        private uint LoadArguments(StringNode node)
        {
            if (node.Type is not (StringNode.ReferenceWithArguments or StringNode.DoubleReferenceWithArguments))
            {
                return 0;
            }

            uint count = memory.ReadWord(node.Content + 4);

            if (count > memory.Size / 4)
            {
                throw new GlulxException("The table for compressed strings is damaged.");
            }

            if (arguments.Length < count)
            {
                arguments = new uint[count];
            }

            for (uint i = 0; i < count; i++)
            {
                arguments[i] = memory.ReadWord(node.Content + 8 + 4 * i);
            }

            return count;
        }

        /// <summary>
        /// At the end of a string or number, takes the call stub off the stack that says how to go on: with the string it's in, or, if
        /// it's over, with an instruction.
        /// </summary>
        private (bool IsOver, Instruction? Next, uint Address, int Bit) EndString()
        {
            if (stackPointer < StubSize)
            {
                ThrowStackUnderflow();
            }

            stackPointer -= StubSize;

            uint kind = ReadStack(stackPointer);
            uint value = ReadStack(stackPointer + 4);
            uint programCounter = ReadStack(stackPointer + 8);

            return kind switch
            {
                ResumeAfterString => (true, PopCaller(programCounter), 0, 0),
                ResumeCompressedString => (false, null, programCounter, (int)value),
                _ => throw new GlulxException($"The stack is damaged: a string in something of kind {kind:X}."),
            };
        }
    }
}
