namespace GLR
{
    /// <summary>
    /// The blocks of memory that a game allocates while it runs (<c>malloc</c>), after the end of its own memory. They're found the
    /// same way as in Glulxe, so the addresses are the same too.
    /// </summary>
    internal class GlulxHeap
    {
        private const uint MinExtension = 256;

        private readonly GlulxMemory memory;

        // all of the heap, in order of address
        private List<Block> blocks = [];
        private int allocatedCount;

        public GlulxHeap(GlulxMemory memory)
        {
            this.memory = memory;
        }

        /// <summary>Where the heap starts. Zero if nothing is allocated.</summary>
        public uint Start { get; private set; }

        public bool IsActive => Start != 0;

        /// <summary>Returns the address of a new block, or zero if there's no room.</summary>
        public uint Allocate(uint length)
        {
            if (length is 0 or > int.MaxValue)
            {
                throw new GlulxException($"Allocating {(int)length} bytes.");
            }

            int index = FindFree(length);

            if (index < 0)
            {
                index = Extend(length);

                if (index < 0)
                {
                    return 0;
                }
            }

            Block block = blocks[index];

            blocks[index] = new Block(block.Address, length, IsFree: false);

            if (block.Length > length)
            {
                blocks.Insert(index + 1, new Block(block.Address + length, block.Length - length, IsFree: true));
            }

            allocatedCount++;

            return block.Address;
        }

        public void Free(uint address)
        {
            int index = blocks.FindIndex(block => block.Address == address && !block.IsFree);

            if (index < 0)
            {
                throw new GlulxException($"Freeing memory that isn't allocated: 0x{address:X}.");
            }

            blocks[index] = blocks[index] with { IsFree = true };
            allocatedCount--;

            if (allocatedCount == 0)
            {
                uint start = Start;

                Clear();
                memory.Resize(start);
            }
        }

        /// <summary>Forgets all blocks. The size of memory stays as it is.</summary>
        public void Clear()
        {
            blocks.Clear();
            allocatedCount = 0;
            Start = 0;
        }

        /// <summary>The allocated blocks.</summary>
        public HeapState Capture() => new(Start, blocks.Where(block => !block.IsFree).Select(block => (block.Address, block.Length)).ToArray());

        /// <summary>Sets the blocks, when memory has the size that goes with them.</summary>
        public void Restore(HeapState state)
        {
            Clear();

            if (state.Start == 0 || state.Blocks.Length == 0)
            {
                return;
            }

            Start = state.Start;
            allocatedCount = state.Blocks.Length;

            uint end = Start;

            foreach ((uint address, uint length) in state.Blocks)
            {
                AddFree(end, address);
                blocks.Add(new Block(address, length, IsFree: false));

                end = address + length;
            }

            AddFree(end, memory.Size);
        }

        private void AddFree(uint start, uint end)
        {
            if (end > start)
            {
                blocks.Add(new Block(start, end - start, IsFree: true));
            }
        }

        private int FindFree(uint length)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                if (!blocks[i].IsFree)
                {
                    continue;
                }

                // Only as many as needed, as Glulxe does
                while (blocks[i].Length < length && i + 1 < blocks.Count && blocks[i + 1].IsFree)
                {
                    blocks[i] = blocks[i] with { Length = blocks[i].Length + blocks[i + 1].Length };
                    blocks.RemoveAt(i + 1);
                }

                if (blocks[i].Length >= length)
                {
                    return i;
                }
            }

            return -1;
        }

        private int Extend(uint length)
        {
            uint oldEnd = memory.Size;

            ulong extension = Math.Max(Math.Max(length, MinExtension), IsActive ? oldEnd - Start : 0);
            extension = (extension + 0xFF) & ~0xFFUL;

            if (oldEnd + extension > GlulxMemory.MaxSize)
            {
                return -1;
            }

            memory.Resize(oldEnd + (uint)extension);

            if (!IsActive)
            {
                Start = oldEnd;
            }

            if (blocks.Count > 0 && blocks[^1].IsFree)
            {
                blocks[^1] = blocks[^1] with { Length = blocks[^1].Length + (uint)extension };
            }
            else
            {
                blocks.Add(new Block(oldEnd, (uint)extension, IsFree: true));
            }

            return blocks.Count - 1;
        }

        private readonly record struct Block(uint Address, uint Length, bool IsFree);
    }

    /// <summary>The allocated blocks at some time, in order of address. It never changes.</summary>
    internal record HeapState(uint Start, (uint Address, uint Length)[] Blocks);
}
