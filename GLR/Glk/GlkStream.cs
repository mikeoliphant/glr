using System.Buffers.Binary;
using System.Text;

namespace GLR
{
    /// <summary>Something that a game can print to or read from, one character at a time.</summary>
    internal abstract class GlkStream
    {
        /// <summary>What is read at the end.</summary>
        public const int End = -1;

        protected const uint Unprintable = '?';

        protected GlkStream(uint id, uint rock)
        {
            Id = id;
            Rock = rock;
        }

        public uint Id { get; }

        public uint Rock { get; }

        public uint ReadCount { get; private set; }

        public uint WriteCount { get; private set; }

        public virtual uint Position => 0;

        public void Put(uint character)
        {
            WriteCount++;
            Write(character);
        }

        public int Get()
        {
            int character = Read();

            if (character != End)
            {
                ReadCount++;
            }

            return character;
        }

        public virtual void SetStyle(GlkStyle style)
        {
        }

        public virtual void SetPosition(int position, uint mode)
        {
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in bytes)
            {
                Put(value);
            }
        }

        /// <summary>Reads what's left as bytes.</summary>
        public byte[] ReadBytes()
        {
            List<byte> bytes = [];

            for (int value = Get(); value != End; value = Get())
            {
                bytes.Add((byte)value);
            }

            return bytes.ToArray();
        }

        /// <summary>A copy, for a machine with this memory.</summary>
        public virtual GlkStream Copy(GlulxMemory newMemory) => (GlkStream)MemberwiseClone();

        /// <summary>Writes what a <see cref="MachineState"/> has of it, besides its numbers.</summary>
        internal void Write(BinaryWriter writer)
        {
            writer.Write((byte)Kind);
            writer.Write(ReadCount);
            writer.Write(WriteCount);

            WriteContents(writer);
        }

        /// <summary>Reads a stream. One of a window is attached to it.</summary>
        internal static GlkStream Read(BinaryReader reader, List<GlkWindow> windows)
        {
            uint id = reader.ReadUInt32();
            uint rock = reader.ReadUInt32();
            StreamKind kind = (StreamKind)reader.ReadByte();
            uint readCount = reader.ReadUInt32();
            uint writeCount = reader.ReadUInt32();

            GlkStream stream = kind switch
            {
                StreamKind.Window => windows.Find(window => window.Stream.Id == id)?.Stream ?? throw new FormatException("a window is missing."),
                StreamKind.Memory => GlkMemoryStream.ReadContents(reader, id, rock),
                StreamKind.Data => GlkDataStream.ReadContents(reader, id, rock),
                _ => throw new FormatException("a stream in it is wrong."),
            };

            stream.ReadCount = readCount;
            stream.WriteCount = writeCount;

            return stream;
        }

        protected abstract StreamKind Kind { get; }

        protected virtual void WriteContents(BinaryWriter writer)
        {
        }

        protected abstract void Write(uint character);

        protected virtual int Read() => End;

        protected static long FindPosition(int position, uint mode, long current, long end)
        {
            const uint FromCurrent = 1;
            const uint FromEnd = 2;

            long start = mode switch
            {
                FromCurrent => current,
                FromEnd => end,
                _ => 0,
            };

            return Math.Clamp(start + position, 0, end);
        }
    }

    internal enum StreamKind : byte
    {
        Window,
        Memory,
        Data,
    }

    /// <summary>What is printed in a window.</summary>
    internal class GlkWindowStream : GlkStream
    {
        private GlkWindow window;

        public GlkWindowStream(uint id, GlkWindow window)
            : base(id, 0)
        {
            this.window = window;
        }

        public GlkWindow Window => window;

        protected override StreamKind Kind => StreamKind.Window;

        /// <summary>Another stream that gets a copy, such as a transcript.</summary>
        public GlkStream? Echo { get; set; }

        /// <summary>Has a copy belong to the copy of the window.</summary>
        public void Attach(GlkWindow newWindow)
        {
            window = newWindow;
            newWindow.Stream = this;
        }

        public override void SetStyle(GlkStyle style)
        {
            window.SetStyle(style);
            Echo?.SetStyle(style);
        }

        protected override void Write(uint character)
        {
            window.Put(character);
            Echo?.Put(character);
        }
    }

    /// <summary>A part of the machine's memory, with a character in each byte or word.</summary>
    internal class GlkMemoryStream : GlkStream
    {
        private GlulxMemory memory;
        private readonly uint address;
        private readonly uint length;
        private readonly bool isUni;
        private readonly GlkFileMode mode;

        private uint position;

        // how much there is to read, or to seek to
        private uint end;

        public GlkMemoryStream(uint id, uint rock, GlulxMemory memory, uint address, uint length, bool isUni, GlkFileMode mode)
            : base(id, rock)
        {
            this.memory = memory;
            this.address = address;
            this.length = address == 0 ? 0 : length;
            this.isUni = isUni;
            this.mode = mode;

            end = mode == GlkFileMode.Write ? 0 : this.length;
        }

        public override uint Position => position;

        protected override StreamKind Kind => StreamKind.Memory;

        protected override void WriteContents(BinaryWriter writer)
        {
            writer.Write(address);
            writer.Write(length);
            writer.Write(isUni);
            writer.Write((int)mode);
            writer.Write(position);
            writer.Write(end);
        }

        /// <summary>Reads one that has no memory until it's copied to a machine.</summary>
        public static GlkMemoryStream ReadContents(BinaryReader reader, uint id, uint rock) =>
            new(id, rock, null!, reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadBoolean(), (GlkFileMode)reader.ReadInt32())
            {
                position = reader.ReadUInt32(),
                end = reader.ReadUInt32(),
            };

        public override GlkStream Copy(GlulxMemory newMemory)
        {
            GlkMemoryStream copy = (GlkMemoryStream)base.Copy(newMemory);

            copy.memory = newMemory;

            return copy;
        }

        public override void SetPosition(int newPosition, uint seekMode) =>
            position = (uint)FindPosition(newPosition, seekMode, position, end);

        protected override void Write(uint character)
        {
            if (mode == GlkFileMode.Read || position >= length)
            {
                return;
            }

            if (isUni)
            {
                memory.WriteWord(address + 4 * position, character);
            }
            else
            {
                memory.WriteByte(address + position, (byte)(character > byte.MaxValue ? Unprintable : character));
            }

            position++;
            end = Math.Max(end, position);
        }

        protected override int Read()
        {
            if (mode == GlkFileMode.Write || position >= end)
            {
                return End;
            }

            int character = isUni ? (int)memory.ReadWord(address + 4 * position) : memory.ReadByte(address + position);

            position++;

            return character;
        }
    }

    internal enum GlkEncoding
    {
        /// <summary>A byte for each character: Latin-1.</summary>
        Bytes,

        /// <summary>A big-endian word for each character.</summary>
        Words,

        Utf8,
    }

    /// <summary>A file or resource. All of it is in memory while it's open.</summary>
    internal class GlkDataStream : GlkStream
    {
        private readonly GlkEncoding encoding;
        private readonly GlkFileMode mode;

        private byte[] data;
        private int length;
        private int position;

        /// <param name="fileName">Null for a resource.</param>
        public GlkDataStream(uint id, uint rock, string? fileName, byte[] contents, GlkEncoding encoding, GlkFileMode mode)
            : base(id, rock)
        {
            FileName = fileName;
            this.encoding = encoding;
            this.mode = mode;

            data = mode == GlkFileMode.Write ? [] : contents;
            length = data.Length;
            position = mode == GlkFileMode.WriteAppend ? length : 0;

            // Also if nothing is written, the file is made
            IsChanged = mode != GlkFileMode.Read;
        }

        public string? FileName { get; }

        /// <summary>Whether it's different from the file.</summary>
        public bool IsChanged { get; set; }

        public byte[] Contents => data.AsSpan(0, length).ToArray();

        private int CharacterSize => encoding == GlkEncoding.Words ? 4 : 1;

        public override uint Position => (uint)(position / CharacterSize);

        protected override StreamKind Kind => StreamKind.Data;

        protected override void WriteContents(BinaryWriter writer)
        {
            writer.WriteOptional(FileName);
            writer.WriteBytes(Contents);
            writer.Write((int)encoding);
            writer.Write((int)mode);
            writer.Write(position);
            writer.Write(IsChanged);
        }

        public static GlkDataStream ReadContents(BinaryReader reader, uint id, uint rock)
        {
            string? fileName = reader.ReadOptionalString();
            byte[] contents = reader.ReadBytes();

            return new GlkDataStream(id, rock, fileName, contents, (GlkEncoding)reader.ReadInt32(), (GlkFileMode)reader.ReadInt32())
            {
                data = contents,
                length = contents.Length,
                position = reader.ReadInt32(),
                IsChanged = reader.ReadBoolean(),
            };
        }

        public override GlkStream Copy(GlulxMemory newMemory)
        {
            GlkDataStream copy = (GlkDataStream)base.Copy(newMemory);

            copy.data = (byte[])data.Clone();

            return copy;
        }

        public override void SetPosition(int newPosition, uint seekMode) =>
            position = (int)FindPosition(newPosition, seekMode, position / CharacterSize, length / CharacterSize) * CharacterSize;

        protected override void Write(uint character)
        {
            if (mode == GlkFileMode.Read)
            {
                return;
            }

            Span<byte> bytes = stackalloc byte[4];
            int count = 1;

            switch (encoding)
            {
                case GlkEncoding.Words:
                    BinaryPrimitives.WriteUInt32BigEndian(bytes, character);
                    count = 4;
                    break;

                case GlkEncoding.Utf8:
                    Rune rune = Rune.IsValid(character) ? new Rune(character) : Rune.ReplacementChar;
                    count = rune.EncodeToUtf8(bytes);
                    break;

                default:
                    bytes[0] = (byte)(character > byte.MaxValue ? Unprintable : character);
                    break;
            }

            if (position + count > data.Length)
            {
                Array.Resize(ref data, Math.Max(256, 2 * (position + count)));
            }

            bytes[..count].CopyTo(data.AsSpan(position));

            position += count;
            length = Math.Max(length, position);
            IsChanged = true;
        }

        protected override int Read()
        {
            if (mode is GlkFileMode.Write or GlkFileMode.WriteAppend || position + CharacterSize > length)
            {
                return End;
            }

            ReadOnlySpan<byte> rest = data.AsSpan(position, length - position);

            switch (encoding)
            {
                case GlkEncoding.Words:
                    position += 4;

                    return BinaryPrimitives.ReadInt32BigEndian(rest);

                case GlkEncoding.Utf8:
                    Rune.DecodeFromUtf8(rest, out Rune rune, out int count);
                    position += count;

                    return rune.Value;

                default:
                    position++;

                    return rest[0];
            }
        }
    }
}
