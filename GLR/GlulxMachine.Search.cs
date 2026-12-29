using System.Buffers.Binary;

namespace GLR
{
    public partial class GlulxMachine
    {
        [Flags]
        private enum SearchOptions : uint
        {
            /// <summary>The key is an address where the real key is.</summary>
            KeyIndirect = 1,

            /// <summary>Stop at a key that is zero.</summary>
            ZeroKeyTerminates = 2,

            /// <summary>Return the index of what's found, or -1, and not its address or 0.</summary>
            ReturnIndex = 4,
        }

        private uint LinearSearch(uint key, uint keySize, uint start, uint structSize, uint count, uint keyOffset, SearchOptions options)
        {
            Span<byte> buffer = stackalloc byte[4];
            ReadOnlySpan<byte> wanted = GetKey(key, keySize, options, buffer);

            bool returnsIndex = options.HasFlag(SearchOptions.ReturnIndex);
            bool stopsAtZero = options.HasFlag(SearchOptions.ZeroKeyTerminates);

            for (uint i = 0; i < count; i++)
            {
                uint address = start + i * structSize;
                ReadOnlySpan<byte> found = memory.Read(address + keyOffset, keySize);

                if (found.SequenceEqual(wanted))
                {
                    return returnsIndex ? i : address;
                }

                if (stopsAtZero && !found.ContainsAnyExcept((byte)0))
                {
                    break;
                }
            }

            return returnsIndex ? uint.MaxValue : 0;
        }

        private uint BinarySearch(uint key, uint keySize, uint start, uint structSize, uint count, uint keyOffset, SearchOptions options)
        {
            Span<byte> buffer = stackalloc byte[4];
            ReadOnlySpan<byte> wanted = GetKey(key, keySize, options, buffer);

            bool returnsIndex = options.HasFlag(SearchOptions.ReturnIndex);
            uint bottom = 0;
            uint top = count;

            while (bottom < top)
            {
                uint middle = bottom + (top - bottom) / 2;
                uint address = start + middle * structSize;
                int order = memory.Read(address + keyOffset, keySize).SequenceCompareTo(wanted);

                if (order == 0)
                {
                    return returnsIndex ? middle : address;
                }

                if (order < 0)
                {
                    bottom = middle + 1;
                }
                else
                {
                    top = middle;
                }
            }

            return returnsIndex ? uint.MaxValue : 0;
        }

        private uint LinkedSearch(uint key, uint keySize, uint start, uint keyOffset, uint nextOffset, SearchOptions options)
        {
            Span<byte> buffer = stackalloc byte[4];
            ReadOnlySpan<byte> wanted = GetKey(key, keySize, options, buffer);

            bool stopsAtZero = options.HasFlag(SearchOptions.ZeroKeyTerminates);

            for (uint address = start; address != 0; address = memory.ReadWord(address + nextOffset))
            {
                ReadOnlySpan<byte> found = memory.Read(address + keyOffset, keySize);

                if (found.SequenceEqual(wanted))
                {
                    return address;
                }

                if (stopsAtZero && !found.ContainsAnyExcept((byte)0))
                {
                    break;
                }
            }

            return 0;
        }

        private ReadOnlySpan<byte> GetKey(uint key, uint size, SearchOptions options, Span<byte> buffer)
        {
            if (options.HasFlag(SearchOptions.KeyIndirect))
            {
                return memory.Read(key, size);
            }

            if (size is not (1 or 2 or 4))
            {
                throw new GlulxException($"Searching for a key of {size} bytes.");
            }

            BinaryPrimitives.WriteUInt32BigEndian(buffer, key);

            return buffer[(4 - (int)size)..];
        }
    }
}
