using System.Buffers.Binary;

namespace GLR
{
    /// <summary>A file in a Blorb that the game can read as data.</summary>
    /// <param name="IsText">Whether it's text (in UTF-8) or binary data, which matters only for Unicode streams.</param>
    internal record DataResource(byte[] Data, bool IsText);

    /// <summary>The parts of a Blorb, a story packed together with its resources, that are used here: no pictures and sounds.</summary>
    internal class Blorb
    {
        // "FORM", the size and "IFRS"; then for each chunk, its type and size
        private const int HeaderSize = 12;
        private const int ChunkHeaderSize = 8;
        private const int ResourceEntrySize = 12;

        private Blorb(byte[] story, Dictionary<uint, DataResource> resources)
        {
            Story = story;
            Resources = resources;
        }

        public byte[] Story { get; }

        public Dictionary<uint, DataResource> Resources { get; }

        public static bool IsBlorb(ReadOnlySpan<byte> file) =>
            file.Length >= HeaderSize && file.StartsWith("FORM"u8) && file[8..].StartsWith("IFRS"u8);

        public static Blorb Read(ReadOnlySpan<byte> file)
        {
            byte[]? story = null;
            Dictionary<uint, DataResource> resources = [];

            ReadOnlySpan<byte> index = FindIndex(file);

            for (int at = 4; at + ResourceEntrySize <= index.Length; at += ResourceEntrySize)
            {
                ReadOnlySpan<byte> usage = index.Slice(at, 4);
                uint number = BinaryPrimitives.ReadUInt32BigEndian(index[(at + 4)..]);
                uint start = BinaryPrimitives.ReadUInt32BigEndian(index[(at + 8)..]);

                if (usage.SequenceEqual("Exec"u8))
                {
                    ReadOnlySpan<byte> chunk = ReadChunk(file, start, out ReadOnlySpan<byte> type);

                    if (!type.SequenceEqual("GLUL"u8))
                    {
                        throw new GlulxException("The story in this Blorb isn't a Glulx game.");
                    }

                    story = chunk.ToArray();
                }
                else if (usage.SequenceEqual("Data"u8))
                {
                    ReadOnlySpan<byte> chunk = ReadChunk(file, start, out ReadOnlySpan<byte> type);

                    // A FORM, such as a saved game, is read with its own header
                    byte[] data = type.SequenceEqual("FORM"u8)
                        ? file.Slice((int)start, chunk.Length + ChunkHeaderSize).ToArray()
                        : chunk.ToArray();

                    resources[number] = new DataResource(data, type.SequenceEqual("TEXT"u8));
                }
            }

            if (story == null)
            {
                throw new GlulxException("There's no story in this Blorb.");
            }

            return new Blorb(story, resources);
        }

        private static ReadOnlySpan<byte> FindIndex(ReadOnlySpan<byte> file)
        {
            ReadOnlySpan<byte> index = ReadChunk(file, HeaderSize, out ReadOnlySpan<byte> type);

            if (!type.SequenceEqual("RIdx"u8))
            {
                throw new GlulxException("This Blorb has no index.");
            }

            return index;
        }

        private static ReadOnlySpan<byte> ReadChunk(ReadOnlySpan<byte> file, uint start, out ReadOnlySpan<byte> type)
        {
            if (start > file.Length - ChunkHeaderSize)
            {
                throw new GlulxException("This Blorb is damaged.");
            }

            ReadOnlySpan<byte> chunk = file[(int)start..];
            uint size = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);

            if (size > chunk.Length - ChunkHeaderSize)
            {
                throw new GlulxException("This Blorb is damaged.");
            }

            type = chunk[..4];

            return chunk.Slice(ChunkHeaderSize, (int)size);
        }
    }
}
