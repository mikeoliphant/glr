using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GLR
{
    /// <summary>
    /// A machine's main memory. It keeps track of the pages that were written, so that saving and restoring its contents only takes
    /// what changed: a <see cref="MemoryState"/> shares all other pages with the one before.
    /// </summary>
    internal class GlulxMemory
    {
        /// <summary>More than any game needs, and safe to calculate with.</summary>
        public const uint MaxSize = 0x40000000;

        private const int PageBits = 10;
        private const int PageSize = 1 << PageBits;

        private static readonly byte[] ZeroPage = new byte[PageSize];

        private readonly uint ramStart;

        // can be longer than the memory, so that growing and shrinking by turns costs little
        private byte[] data;
        private uint size;

        // the contents when last captured or restored; those of pages written since are out of date
        private byte[][] pages;
        private bool[] isWritten;

        public GlulxMemory(GlulxGame game)
        {
            ramStart = game.RamStart;
            size = game.MemoryEnd;
            data = new byte[size];
            pages = (byte[][])game.Pages.Clone();
            isWritten = new bool[pages.Length];

            game.Image.CopyTo(data, 0);
        }

        public uint Size => size;

        public uint RamStart => ramStart;

        public static byte[][] MakePages(byte[] image, uint size)
        {
            byte[][] pages = new byte[PageCount(size)][];

            for (int page = 0; page < pages.Length; page++)
            {
                int start = page << PageBits;

                pages[page] = start < image.Length ? CopyPage(image, start, image.Length) : ZeroPage;
            }

            return pages;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte ReadByte(uint address)
        {
            if (address >= size)
            {
                ThrowRead(address);
            }

            return At(address);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ushort ReadShort(uint address)
        {
            if (address > size - 2)
            {
                ThrowRead(address);
            }

            return BinaryPrimitives.ReverseEndianness(Unsafe.ReadUnaligned<ushort>(ref At(address)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadWord(uint address)
        {
            if (address > size - 4)
            {
                ThrowRead(address);
            }

            return BinaryPrimitives.ReverseEndianness(Unsafe.ReadUnaligned<uint>(ref At(address)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteByte(uint address, byte value)
        {
            if (address < ramStart || address >= size)
            {
                ThrowWrite(address);
            }

            isWritten[address >> PageBits] = true;
            At(address) = value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteShort(uint address, ushort value)
        {
            if (address < ramStart || address > size - 2)
            {
                ThrowWrite(address);
            }

            isWritten[address >> PageBits] = true;
            isWritten[(address + 1) >> PageBits] = true;
            Unsafe.WriteUnaligned(ref At(address), BinaryPrimitives.ReverseEndianness(value));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteWord(uint address, uint value)
        {
            if (address < ramStart || address > size - 4)
            {
                ThrowWrite(address);
            }

            isWritten[address >> PageBits] = true;
            isWritten[(address + 3) >> PageBits] = true;
            Unsafe.WriteUnaligned(ref At(address), BinaryPrimitives.ReverseEndianness(value));
        }

        /// <summary>For an address that's always there.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadWordUnchecked(uint address) => BinaryPrimitives.ReverseEndianness(Unsafe.ReadUnaligned<uint>(ref At(address)));

        /// <summary>For an address that's always there, and in RAM.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteWordUnchecked(uint address, uint value)
        {
            isWritten[address >> PageBits] = true;
            isWritten[(address + 3) >> PageBits] = true;
            Unsafe.WriteUnaligned(ref At(address), BinaryPrimitives.ReverseEndianness(value));
        }

        /// <summary>A bit of the array of bits at an address. The number of the bit can be negative.</summary>
        public uint ReadBit(uint address, uint bit) => (uint)(ReadByte(address + (uint)((int)bit >> 3)) >> (int)(bit & 7)) & 1;

        public void WriteBit(uint address, uint bit, uint value)
        {
            address += (uint)((int)bit >> 3);

            int mask = 1 << (int)(bit & 7);
            byte old = ReadByte(address);

            WriteByte(address, (byte)(value != 0 ? old | mask : old & ~mask));
        }

        public ReadOnlySpan<byte> Read(uint address, uint length)
        {
            if ((ulong)address + length > size)
            {
                ThrowRead(address);
            }

            return data.AsSpan((int)address, (int)length);
        }

        public void Write(uint address, ReadOnlySpan<byte> bytes)
        {
            if (!bytes.IsEmpty)
            {
                bytes.CopyTo(GetWritable(address, (uint)bytes.Length));
            }
        }

        public void Clear(uint address, uint length)
        {
            if (length > 0)
            {
                GetWritable(address, length).Clear();
            }
        }

        /// <summary>Copies within memory, also if the two places overlap.</summary>
        public void Copy(uint from, uint to, uint length)
        {
            if (length > 0)
            {
                Read(from, length).CopyTo(GetWritable(to, length));
            }
        }

        /// <summary>Changes the size. What's added is zero.</summary>
        public void Resize(uint newSize)
        {
            if (newSize == size)
            {
                return;
            }

            if (newSize > data.Length)
            {
                Array.Resize(ref data, (int)newSize);
            }

            // also what is left from when it was larger before
            if (newSize > size)
            {
                data.AsSpan((int)size, (int)(newSize - size)).Clear();
            }

            int oldCount = pages.Length;
            int newCount = PageCount(newSize);

            Array.Resize(ref pages, newCount);
            Array.Resize(ref isWritten, newCount);

            if (newCount > oldCount)
            {
                pages.AsSpan(oldCount).Fill(ZeroPage);
            }

            // The page at the old or new end can have lost or gained bytes that its copy doesn't know of
            isWritten[(Math.Min(size, newSize) - 1) >> PageBits] = true;

            size = newSize;
        }

        public MemoryState Capture()
        {
            for (int page = 0; page < pages.Length; page++)
            {
                if (isWritten[page])
                {
                    pages[page] = CopyPage(data, page << PageBits, (int)size);
                    isWritten[page] = false;
                }
            }

            return new MemoryState(size, (byte[][])pages.Clone());
        }

        public void Restore(MemoryState state) => Restore(state.Size, state.Pages);

        public void Restore(uint newSize, byte[][] newPages)
        {
            Resize(newSize);

            for (int page = 0; page < pages.Length; page++)
            {
                if (!isWritten[page] && ReferenceEquals(pages[page], newPages[page]))
                {
                    continue;
                }

                int start = page << PageBits;
                int length = Math.Min(PageSize, (int)size - start);

                newPages[page].AsSpan(0, length).CopyTo(data.AsSpan(start));
                pages[page] = newPages[page];
                isWritten[page] = false;
            }
        }

        private static int PageCount(uint size) => (int)((size + PageSize - 1) >> PageBits);

        private static byte[] CopyPage(byte[] from, int start, int end)
        {
            byte[] page = new byte[PageSize];

            from.AsSpan(start, Math.Min(PageSize, end - start)).CopyTo(page);

            return page;
        }

        private Span<byte> GetWritable(uint address, uint length)
        {
            if (address < ramStart || (ulong)address + length > size)
            {
                ThrowWrite(address);
            }

            uint firstPage = address >> PageBits;
            uint lastPage = (address + length - 1) >> PageBits;

            isWritten.AsSpan((int)firstPage, (int)(lastPage - firstPage + 1)).Fill(true);

            return data.AsSpan((int)address, (int)length);
        }

        // only for addresses that were checked: this doesn't
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ref byte At(uint address) => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(data), address);

        private static void ThrowRead(uint address) => throw new GlulxException($"Reading outside of memory: 0x{address:X}.");

        private static void ThrowWrite(uint address) => throw new GlulxException($"Writing outside of RAM: 0x{address:X}.");
    }

    /// <summary>What was in memory at some time. It never changes.</summary>
    internal record MemoryState(uint Size, byte[][] Pages);
}
