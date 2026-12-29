namespace GLR
{
    public partial class Glk
    {
        /// <summary>One that belongs to no machine, and only keeps a state.</summary>
        private Glk()
        {
            machine = null!;
            memory = null!;
        }

        /// <summary>A copy that doesn't change any more. <see cref="Files"/> isn't part of it.</summary>
        internal Glk Capture()
        {
            Glk copy = new();

            copy.CopyFrom(this);

            return copy;
        }

        /// <summary>Takes over everything from another one but its files. The windows are new objects, with the same numbers.</summary>
        internal void CopyFrom(Glk other)
        {
            Dictionary<GlkWindow, GlkWindow> windowCopies = other.windows.ToDictionary(window => window, window => window.Copy());
            Dictionary<GlkStream, GlkStream> streamCopies = [];

            foreach (GlkStream stream in other.streams)
            {
                GlkStream copy = stream.Copy(memory);

                if (copy is GlkWindowStream ofWindow)
                {
                    ofWindow.Attach(windowCopies[ofWindow.Window]);
                }

                streamCopies.Add(stream, copy);
            }

            foreach (GlkWindowStream stream in streamCopies.Values.OfType<GlkWindowStream>())
            {
                stream.Echo = stream.Echo == null ? null : streamCopies[stream.Echo];
            }

            foreach (GlkWindow window in windowCopies.Values)
            {
                window.Glk = this;
                window.UpdateReferences(windowCopies);
            }

            windows.Clear();
            windows.AddRange(other.windows.Select(window => windowCopies[window]));

            streams.Clear();
            streams.AddRange(other.streams.Select(stream => streamCopies[stream]));

            fileReferences.Clear();
            fileReferences.AddRange(other.fileReferences);

            events.Clear();

            foreach (GlkEvent each in other.events)
            {
                events.Enqueue(each);
            }

            lastId = other.lastId;
            root = other.root == null ? null : windowCopies[other.root];
            currentStream = other.currentStream == null ? null : streamCopies[other.currentStream];

            waiting = other.waiting;
            hasStartedTurn = other.hasStartedTurn;
            eventAddress = other.eventAddress;

            fileUsage = other.fileUsage;
            fileRock = other.fileRock;
            isFileChosen = other.isFileChosen;
            chosenFile = other.chosenFile;
            FileRequest = other.FileRequest;

            TimerInterval = other.TimerInterval;
            ScreenWidth = other.ScreenWidth;
            ScreenHeight = other.ScreenHeight;
        }
    }
}
