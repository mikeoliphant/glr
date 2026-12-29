namespace GLR.Tests
{
    public class ReadStringTests
    {
        private readonly GlulxGame game = GlulxGame.Load(Path.Combine(AppContext.BaseDirectory, "Stories", "glulxercise.ulx"));

        /// <summary>All of the game's text is in compressed strings in ROM.</summary>
        [Fact]
        public void ReadsStrings()
        {
            GlulxMachine machine = new(game);
            HashSet<string> found = [];

            for (uint address = 0; address < game.RamStart; address++)
            {
                if (machine.ReadByte(address) == 0xE1 && machine.ReadString(address) is string text)
                {
                    found.Add(text);
                }
            }

            Assert.Contains("Class", found);
            Assert.Contains("Routine", found);
        }

        [Fact]
        public void NotEverythingIsAString()
        {
            GlulxMachine machine = new(game);

            Assert.Null(machine.ReadString(0));
            Assert.Null(machine.ReadString(game.StartFunction));
            Assert.Null(machine.ReadString(uint.MaxValue));
        }
    }
}
