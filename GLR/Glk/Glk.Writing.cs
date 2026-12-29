namespace GLR
{
    // Streams and windows refer to each other by their numbers here
    public partial class Glk
    {
        /// <summary>Writes everything that a <see cref="MachineState"/> has of it.</summary>
        internal void Write(BinaryWriter writer)
        {
            writer.WriteList(windows, window =>
            {
                writer.Write((int)window.Kind);
                writer.Write(window.Id);
                writer.Write(window.Rock);
                writer.Write(window.Stream.Id);
                window.Write(writer);
            });

            foreach (GlkPair pair in windows.OfType<GlkPair>())
            {
                writer.Write(pair.First.Id);
                writer.Write(pair.Second.Id);
                writer.Write(pair.Key?.Id ?? 0);
            }

            writer.WriteList(streams, stream =>
            {
                writer.Write(stream.Id);
                writer.Write(stream.Rock);
                stream.Write(writer);
            });

            foreach (GlkWindowStream stream in streams.OfType<GlkWindowStream>())
            {
                writer.Write(stream.Echo?.Id ?? 0);
            }

            writer.WriteList(fileReferences, reference =>
            {
                writer.Write(reference.Id);
                writer.Write(reference.Rock);
                writer.Write(reference.Name);
                writer.Write((int)reference.Usage);
                writer.Write(reference.IsText);
            });

            writer.WriteList(events, each =>
            {
                writer.Write(each.Type);
                writer.Write(each.Window);
                writer.Write(each.Value1);
                writer.Write(each.Value2);
            });

            writer.Write(lastId);
            writer.Write(root?.Id ?? 0);
            writer.Write(currentStream?.Id ?? 0);

            writer.Write((int)waiting);
            writer.Write(hasStartedTurn);
            writer.Write(eventAddress);

            writer.Write(fileUsage);
            writer.Write(fileRock);
            writer.Write(isFileChosen);
            writer.WriteOptional(chosenFile);
            writer.Write((int)(FileRequest?.Usage ?? 0));
            writer.Write((int)(FileRequest?.Mode ?? 0));

            writer.Write(TimerInterval.Ticks);
            writer.Write(ScreenWidth);
            writer.Write(ScreenHeight);
        }

        internal static Glk Read(BinaryReader reader)
        {
            Glk glk = new();

            glk.windows.AddRange(reader.ReadList(() => GlkWindow.Read(reader)));

            foreach (GlkPair pair in glk.windows.OfType<GlkPair>())
            {
                pair.Attach(glk.GetWindow(reader.ReadUInt32()), glk.GetWindow(reader.ReadUInt32()), glk.FindWindow(reader.ReadUInt32()));
            }

            glk.streams.AddRange(reader.ReadList(() => GlkStream.Read(reader, glk.windows)));

            foreach (GlkWindowStream stream in glk.streams.OfType<GlkWindowStream>())
            {
                stream.Echo = glk.FindStream(reader.ReadUInt32());
            }

            glk.fileReferences.AddRange(reader.ReadList(() => new GlkFileReference(reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadString(),
                (GlkFileUsage)reader.ReadInt32(), reader.ReadBoolean())));

            foreach (GlkEvent each in reader.ReadList(() =>
                new GlkEvent(reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32())))
            {
                glk.events.Enqueue(each);
            }

            glk.lastId = reader.ReadUInt32();
            glk.root = glk.FindWindow(reader.ReadUInt32());
            glk.currentStream = glk.FindStream(reader.ReadUInt32());

            glk.waiting = (Waiting)reader.ReadInt32();
            glk.hasStartedTurn = reader.ReadBoolean();
            glk.eventAddress = reader.ReadUInt32();

            glk.fileUsage = reader.ReadUInt32();
            glk.fileRock = reader.ReadUInt32();
            glk.isFileChosen = reader.ReadBoolean();
            glk.chosenFile = reader.ReadOptionalString();

            GlkFileUsage usage = (GlkFileUsage)reader.ReadInt32();
            GlkFileMode mode = (GlkFileMode)reader.ReadInt32();

            // a request always has a mode
            glk.FileRequest = mode == 0 ? null : new GlkFileRequest(usage, mode);

            glk.TimerInterval = new TimeSpan(reader.ReadInt64());
            glk.ScreenWidth = reader.ReadInt32();
            glk.ScreenHeight = reader.ReadInt32();

            return glk;
        }
    }
}
