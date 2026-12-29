namespace GLR
{
    // The functions are defined in the Glulx specification. How they treat missing arguments and errors follows accel.c in Glulxe, by
    // Andrew Plotkin (MIT license, https://github.com/erkyrath/glulxe).
    public partial class GlulxMachine
    {
        // the parameters that the game sets
        private const int ClassesTable = 0;
        private const int FirstIndividualProperty = 1;
        private const int ClassMetaclass = 2;
        private const int ObjectMetaclass = 3;
        private const int RoutineMetaclass = 4;
        private const int StringMetaclass = 5;
        private const int Self = 6;
        private const int AttributeBytes = 7;
        private const int CommonDefaults = 8;

        // The older functions only work with this many attributes, whatever the parameter says
        private const uint OldPropertiesOffset = 16;

        private const uint PropertyEntrySize = 10;
        private const uint IndividualMessages = 8;

        private readonly Dictionary<uint, uint> acceleratedFunctions = [];

        // the same by the number of a function, for those in ROM
        private byte[] accelerations = [];

        private readonly uint[] accelerationParameters = new uint[9];

        /// <summary>What an address in memory is for, as Inform's Z__Region says.</summary>
        private enum Region : uint
        {
            Nothing = 0,
            Object = 1,
            Routine = 2,
            String = 3,
        }

        private static bool IsAcceleratedFunction(uint number) => number is >= 1 and <= 13;

        private void SetAcceleration(uint address, uint number)
        {
            // Fails if there's no function
            Function function = Game.GetFunction(memory, address);

            if (function.Id != 0)
            {
                if (accelerations.Length <= function.Id)
                {
                    Array.Resize(ref accelerations, 2 * function.Id);
                }

                accelerations[function.Id] = IsAcceleratedFunction(number) ? (byte)number : (byte)0;
            }

            if (IsAcceleratedFunction(number))
            {
                acceleratedFunctions[address] = number;
            }
            else
            {
                acceleratedFunctions.Remove(address);
            }
        }

        /// <summary>
        /// Runs a function that the game asked to have replaced, with the first of <see cref="arguments"/>. False if it's another one.
        /// </summary>
        private bool TryAccelerate(uint address, uint count, out uint result)
        {
            if (!acceleratedFunctions.TryGetValue(address, out uint number))
            {
                result = 0;

                return false;
            }

            result = RunAccelerated(number, count);

            return true;
        }

        /// <summary>The number of the accelerated function that replaces one, or zero.</summary>
        private uint FindAcceleration(Function function)
        {
            if (function.Id != 0)
            {
                return function.Id < accelerations.Length ? accelerations[function.Id] : 0u;
            }

            return acceleratedFunctions.GetValueOrDefault(function.Address);
        }

        /// <summary>Runs an accelerated function with the first of <see cref="arguments"/>.</summary>
        private uint RunAccelerated(uint number, uint count)
        {
            uint first = count > 0 ? arguments[0] : 0;
            uint second = count > 1 ? arguments[1] : 0;

            // 2 to 7 do the same as 8 to 13, but for the number of attributes
            bool isOld = number <= 7;

            return number switch
            {
                1 => (uint)FindRegion(first),
                2 or 8 => FindPropertyEntry(first, second, isOld),
                3 or 9 => FindPropertyAddress(first, second, isOld),
                4 or 10 => GetPropertyLength(first, second, isOld),
                5 or 11 => IsOfClass(first, second, isOld) ? 1u : 0,
                6 or 12 => ReadProperty(first, second, isOld),
                _ => HasProperty(first, second, isOld) ? 1u : 0,
            };
        }

        private Region FindRegion(uint address)
        {
            const uint HeaderSize = 36;

            if (address < HeaderSize || address >= memory.Size)
            {
                return Region.Nothing;
            }

            return memory.ReadByte(address) switch
            {
                >= 0xE0 => Region.String,
                >= 0xC0 => Region.Routine,
                >= 0x70 and <= 0x7F when address >= Game.RamStart => Region.Object,
                _ => Region.Nothing,
            };
        }

        /// <summary>Whether an object is a class itself.</summary>
        private bool IsClass(uint obj) =>
            memory.ReadWord(obj + 13 + accelerationParameters[AttributeBytes]) == accelerationParameters[ClassMetaclass];

        private bool IsMetaclass(uint obj) =>
            obj == accelerationParameters[ClassMetaclass] || obj == accelerationParameters[StringMetaclass] ||
            obj == accelerationParameters[RoutineMetaclass] || obj == accelerationParameters[ObjectMetaclass];

        /// <summary>CP__Tab: the entry of a property in an object's table.</summary>
        private uint FindPropertyEntry(uint obj, uint property, bool isOld)
        {
            if (FindRegion(obj) != Region.Object)
            {
                PrintError("[** Programming error: tried to find the \".\" of (something) **]");

                return 0;
            }

            uint offset = isOld ? OldPropertiesOffset : 4 * (3 + accelerationParameters[AttributeBytes] / 4);
            uint table = memory.ReadWord(obj + offset);

            return table == 0 ? 0 : BinarySearch(property, 2, table + 4, PropertyEntrySize, memory.ReadWord(table), 0, 0);
        }

        /// <summary>The entry of a property, if the code that runs now may use it. The property can also be one inherited from a class.</summary>
        private uint FindProperty(uint obj, uint property, bool isOld)
        {
            uint fromClass = 0;

            if ((property & 0xFFFF0000) != 0)
            {
                fromClass = memory.ReadWord(accelerationParameters[ClassesTable] + (property & 0xFFFF) * 4);

                if (!IsOfClass(obj, fromClass, isOld))
                {
                    return 0;
                }

                property >>= 16;
                obj = fromClass;
            }

            uint entry = FindPropertyEntry(obj, property, isOld);

            if (entry == 0)
            {
                return 0;
            }

            if (fromClass == 0 && IsClass(obj) && !IsIndividualMessage(property))
            {
                return 0;
            }

            bool isPrivate = (memory.ReadByte(entry + 9) & 1) != 0;

            return isPrivate && memory.ReadWord(accelerationParameters[Self]) != obj ? 0 : entry;
        }

        /// <summary>Whether a property is one of the messages that all classes have, such as "create".</summary>
        private bool IsIndividualMessage(uint property)
        {
            uint first = accelerationParameters[FirstIndividualProperty];

            return property >= first && property < first + IndividualMessages;
        }

        /// <summary>RA__Pr</summary>
        private uint FindPropertyAddress(uint obj, uint property, bool isOld)
        {
            uint entry = FindProperty(obj, property, isOld);

            return entry == 0 ? 0 : memory.ReadWord(entry + 4);
        }

        /// <summary>RL__Pr</summary>
        private uint GetPropertyLength(uint obj, uint property, bool isOld)
        {
            uint entry = FindProperty(obj, property, isOld);

            return entry == 0 ? 0 : 4u * memory.ReadShort(entry + 2);
        }

        /// <summary>OC__Cl</summary>
        private bool IsOfClass(uint obj, uint wanted, bool isOld)
        {
            const uint ClassesProperty = 2;

            switch (FindRegion(obj))
            {
                case Region.String:
                    return wanted == accelerationParameters[StringMetaclass];

                case Region.Routine:
                    return wanted == accelerationParameters[RoutineMetaclass];

                case Region.Nothing:
                    return false;
            }

            if (wanted == accelerationParameters[ClassMetaclass])
            {
                return IsClass(obj) || IsMetaclass(obj);
            }

            if (wanted == accelerationParameters[ObjectMetaclass])
            {
                return !IsClass(obj) && !IsMetaclass(obj);
            }

            if (wanted == accelerationParameters[StringMetaclass] || wanted == accelerationParameters[RoutineMetaclass])
            {
                return false;
            }

            if (!IsClass(wanted))
            {
                PrintError("[** Programming error: tried to apply 'ofclass' with non-class **]");

                return false;
            }

            uint entry = FindProperty(obj, ClassesProperty, isOld);

            if (entry == 0)
            {
                return false;
            }

            uint classes = memory.ReadWord(entry + 4);

            if (classes == 0)
            {
                return false;
            }

            uint count = memory.ReadShort(entry + 2);

            for (uint i = 0; i < count; i++)
            {
                if (memory.ReadWord(classes + 4 * i) == wanted)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>RV__Pr</summary>
        private uint ReadProperty(uint obj, uint property, bool isOld)
        {
            uint address = FindPropertyAddress(obj, property, isOld);

            if (address != 0)
            {
                return memory.ReadWord(address);
            }

            if (property > 0 && property < accelerationParameters[FirstIndividualProperty])
            {
                return memory.ReadWord(accelerationParameters[CommonDefaults] + 4 * property);
            }

            PrintError("[** Programming error: tried to read (something) **]");

            return 0;
        }

        /// <summary>OP__Pr</summary>
        private bool HasProperty(uint obj, uint property, bool isOld)
        {
            const uint CallMessage = 5;
            const uint PrintMessage = 6;
            const uint PrintToArrayMessage = 7;

            uint first = accelerationParameters[FirstIndividualProperty];

            switch (FindRegion(obj))
            {
                case Region.String:
                    return property == first + PrintMessage || property == first + PrintToArrayMessage;

                case Region.Routine:
                    return property == first + CallMessage;

                case Region.Nothing:
                    return false;
            }

            if (IsIndividualMessage(property) && IsClass(obj))
            {
                return true;
            }

            return FindPropertyAddress(obj, property, isOld) != 0;
        }

        private void PrintError(string message)
        {
            if (ioSystem != IOSystem.Glk)
            {
                return;
            }

            foreach (char character in $"\n{message}\n")
            {
                Glk.PutCharacter(character);
            }
        }
    }
}
