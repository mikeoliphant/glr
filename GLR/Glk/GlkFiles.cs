namespace GLR
{
    /// <summary>
    /// Where a game's files are kept. Games don't write often or much, so files are only read and written as a whole.
    /// </summary>
    public interface IGlkFiles
    {
        /// <summary>The contents of a file, or null if there's no such file.</summary>
        byte[]? Read(string name);

        void Write(string name, byte[] contents);

        void Delete(string name);
    }

    /// <summary>Files that are only in memory. The default, so that a game can't touch the disk unless it's allowed to.</summary>
    public class MemoryFiles : IGlkFiles
    {
        private readonly Dictionary<string, byte[]> files = [];

        public byte[]? Read(string name) => files.GetValueOrDefault(name);

        public void Write(string name, byte[] contents) => files[name] = contents;

        public void Delete(string name) => files.Remove(name);
    }

    /// <summary>
    /// Files in a folder. Names that the game makes up have no folders in them; what the player chose can also be a full path.
    /// </summary>
    public class FolderFiles : IGlkFiles
    {
        private readonly string folder;

        public FolderFiles(string folder)
        {
            this.folder = folder;
        }

        public byte[]? Read(string name)
        {
            string path = Path.Combine(folder, name);

            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        public void Write(string name, byte[] contents)
        {
            Directory.CreateDirectory(folder);

            File.WriteAllBytes(Path.Combine(folder, name), contents);
        }

        public void Delete(string name) => File.Delete(Path.Combine(folder, name));
    }

    /// <summary>A game's reference to a file, which may not exist.</summary>
    internal record GlkFileReference(uint Id, uint Rock, string Name, GlkFileUsage Usage, bool IsText)
    {
        private const uint TypeMask = 0x0F;
        private const uint TextMode = 0x100;

        public static GlkFileReference Create(uint id, uint rock, string name, uint usage) =>
            new(id, rock, name, GetUsage(usage), (usage & TextMode) != 0);

        public static GlkFileUsage GetUsage(uint usage) => (GlkFileUsage)(usage & TypeMask);

        /// <summary>The extension for a file, as the Glk specification recommends.</summary>
        public static string GetExtension(GlkFileUsage usage) => usage switch
        {
            GlkFileUsage.SavedGame => ".glksave",
            GlkFileUsage.Data => ".glkdata",
            _ => ".txt",
        };

        /// <summary>A safe file name for one that the game made up, as the Glk specification recommends.</summary>
        public static string CleanName(string name, uint usage)
        {
            const string Illegal = "/\\<>:\"|?*";

            int period = name.IndexOf('.');

            if (period >= 0)
            {
                name = name[..period];
            }

            name = string.Concat(name.Where(character => !char.IsControl(character) && !Illegal.Contains(character))).Trim();

            return (name == "" ? "null" : name) + GetExtension(GetUsage(usage));
        }
    }
}
