namespace GLR.Tests
{
    public class GlulxMemoryTests
    {
        private static readonly GlulxGame Game = GlulxGame.Load(Path.Combine(AppContext.BaseDirectory, "Stories", "glulxercise.ulx"));

        /// <summary>Compares the memory and its captured states with simple copies, through many random changes.</summary>
        [Fact]
        public void RestoresWhatWasCaptured()
        {
            Random random = new(1);
            GlulxMemory memory = new(Game);
            List<(MemoryState State, byte[] Bytes)> captured = [];

            for (int i = 0; i < 3000; i++)
            {
                uint address = (uint)random.NextInt64(memory.RamStart, memory.Size - 4);

                switch (random.Next(10))
                {
                    case 0:
                        captured.Add((memory.Capture(), memory.Read(0, memory.Size).ToArray()));
                        break;

                    case 1 when captured.Count > 0:
                        (MemoryState state, byte[] bytes) = captured[random.Next(captured.Count)];

                        memory.Restore(state);
                        Assert.True(memory.Read(0, memory.Size).SequenceEqual(bytes));
                        break;

                    case 2:
                        memory.Resize(Game.MemoryEnd + 256 * (uint)random.Next(40));
                        break;

                    case 3:
                        memory.Clear(address, (uint)random.NextInt64(memory.Size - address));
                        break;

                    case 4:
                        memory.WriteByte(address, 0x77);
                        break;

                    default:
                        memory.WriteWord(address, (uint)random.Next());
                        break;
                }
            }
        }

        [Fact]
        public void AddedMemoryIsZero()
        {
            GlulxMemory memory = new(Game);
            uint end = memory.Size;

            memory.Resize(end + 256);
            memory.WriteWord(end + 8, 5);
            memory.Resize(end);
            memory.Resize(end + 512);

            Assert.Equal(0u, memory.ReadWord(end + 8));
        }

        [Fact]
        public void OnlyRamCanBeWritten()
        {
            GlulxMemory memory = new(Game);

            Assert.Throws<GlulxException>(() => memory.WriteByte(memory.RamStart - 1, 0));
            Assert.Throws<GlulxException>(() => memory.WriteWord(memory.Size - 3, 0));
            Assert.Throws<GlulxException>(() => memory.WriteWord(uint.MaxValue, 0));
            Assert.Throws<GlulxException>(() => memory.ReadWord(uint.MaxValue - 1));
        }

        [Fact]
        public void HeapReusesWhatIsFreed()
        {
            GlulxMemory memory = new(Game);
            GlulxHeap heap = new(memory);

            uint first = heap.Allocate(100);
            uint second = heap.Allocate(100);

            heap.Free(first);

            Assert.Equal(Game.MemoryEnd, first);
            Assert.Equal(first, heap.Allocate(50));
            Assert.Throws<GlulxException>(() => heap.Free(first + 1));

            heap.Free(first);
            heap.Free(second);

            Assert.False(heap.IsActive);
            Assert.Equal(Game.MemoryEnd, memory.Size);
        }
    }
}
