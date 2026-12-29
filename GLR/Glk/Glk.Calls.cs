using System.Text;

namespace GLR
{
    // The calls that a game makes, by their numbers in the Glk specification ("Table of Selectors")
    public partial class Glk
    {
        private const uint GlkVersion = 0x00000706;

        // An address that stands for the stack
        private const uint StackAddress = 0xFFFFFFFF;

        /// <summary>
        /// Does what the game asks. If it has to wait for something, <see cref="IsWaiting"/> is true afterwards, and the result comes
        /// from <see cref="TryFinishWaiting"/>.
        /// </summary>
        internal uint Call(uint selector, ReadOnlySpan<uint> arguments)
        {
            switch (selector)
            {
                // ---- general ----

                case 0x0001: // exit
                    machine.Finish();

                    return 0;

                case 0x0002: // set_interrupt_handler
                case 0x0003: // tick
                    return 0;

                case 0x0004: // gestalt
                    return GetGestalt(arguments[0], arguments[1], 0, 0);

                case 0x0005: // gestalt_ext
                    return GetGestalt(arguments[0], arguments[1], arguments[2], arguments[3]);

                // ---- windows ----

                case 0x0020: // window_iterate
                    return Iterate(windows, arguments, window => window.Id, window => window.Rock);

                case 0x0021: // window_get_rock
                    return GetWindow(arguments[0]).Rock;

                case 0x0022: // window_get_root
                    return root?.Id ?? 0;

                case 0x0023: // window_open
                    return OpenWindow(arguments[0], arguments[1], arguments[2], arguments[3], arguments[4]);

                case 0x0024: // window_close
                    CloseWindow(GetWindow(arguments[0]), arguments[1]);

                    return 0;

                case 0x0025: // window_get_size
                {
                    GlkWindow window = GetWindow(arguments[0]);
                    bool hasSize = window.Kind is GlkWindowKind.TextBuffer or GlkWindowKind.TextGrid;

                    WriteReference(arguments[1], hasSize ? (uint)window.Width : 0);
                    WriteReference(arguments[2], hasSize ? (uint)window.Height : 0);

                    return 0;
                }

                case 0x0026: // window_set_arrangement
                    if (GetWindow(arguments[0]) is GlkPair changed)
                    {
                        changed.SetArrangement(arguments[1], arguments[2], FindWindow(arguments[3]));
                        ArrangeWindows();
                    }

                    return 0;

                case 0x0027: // window_get_arrangement
                    if (GetWindow(arguments[0]) is GlkPair pair)
                    {
                        WriteReference(arguments[1], pair.Method);
                        WriteReference(arguments[2], pair.Size);
                        WriteReference(arguments[3], pair.Key?.Id ?? 0);
                    }

                    return 0;

                case 0x0028: // window_get_type
                    return (uint)GetWindow(arguments[0]).Kind;

                case 0x0029: // window_get_parent
                    return GetWindow(arguments[0]).Parent?.Id ?? 0;

                case 0x002A: // window_clear
                    GetWindow(arguments[0]).Clear();

                    return 0;

                case 0x002B: // window_move_cursor
                    GetWindow(arguments[0]).MoveCursor(arguments[1], arguments[2]);

                    return 0;

                case 0x002C: // window_get_stream
                    return GetWindow(arguments[0]).Stream.Id;

                case 0x002D: // window_set_echo_stream
                    GetWindow(arguments[0]).Stream.Echo = FindStream(arguments[1]);

                    return 0;

                case 0x002E: // window_get_echo_stream
                    return GetWindow(arguments[0]).Stream.Echo?.Id ?? 0;

                case 0x002F: // set_window
                    currentStream = FindWindow(arguments[0])?.Stream;

                    return 0;

                case 0x0030: // window_get_sibling
                {
                    GlkWindow window = GetWindow(arguments[0]);

                    return window.Parent?.GetSibling(window).Id ?? 0;
                }

                // ---- streams ----

                case 0x0040: // stream_iterate
                    return Iterate(streams, arguments, stream => stream.Id, stream => stream.Rock);

                case 0x0041: // stream_get_rock
                    return GetStream(arguments[0]).Rock;

                case 0x0042: // stream_open_file
                    return OpenFile(arguments[0], arguments[1], arguments[2], isUni: false);

                case 0x0138: // stream_open_file_uni
                    return OpenFile(arguments[0], arguments[1], arguments[2], isUni: true);

                case 0x0043: // stream_open_memory
                case 0x0139: // stream_open_memory_uni
                    return AddStream(new GlkMemoryStream(++lastId, arguments[3], memory, arguments[0], arguments[1], selector == 0x0139,
                        (GlkFileMode)arguments[2]));

                case 0x0049: // stream_open_resource
                    return OpenResource(arguments[0], arguments[1], isUni: false);

                case 0x013A: // stream_open_resource_uni
                    return OpenResource(arguments[0], arguments[1], isUni: true);

                case 0x0044: // stream_close
                    CloseStream(GetStream(arguments[0]), arguments[1]);

                    return 0;

                case 0x0045: // stream_set_position
                    GetStream(arguments[0]).SetPosition((int)arguments[1], arguments[2]);

                    return 0;

                case 0x0046: // stream_get_position
                    return GetStream(arguments[0]).Position;

                case 0x0047: // stream_set_current
                    currentStream = FindStream(arguments[0]);

                    return 0;

                case 0x0048: // stream_get_current
                    return currentStream?.Id ?? 0;

                // ---- file references ----

                case 0x0060: // fileref_create_temp
                    return AddFileReference(GlkFileReference.CleanName($"temp{lastId + 1}", arguments[0]), arguments[0], arguments[1]);

                case 0x0061: // fileref_create_by_name
                    return AddFileReference(GlkFileReference.CleanName(ReadString(arguments[1]), arguments[0]), arguments[0], arguments[2]);

                case 0x0062: // fileref_create_by_prompt
                    WriteFiles();

                    fileUsage = arguments[0];
                    fileRock = arguments[2];
                    FileRequest = new GlkFileRequest(GlkFileReference.GetUsage(fileUsage), (GlkFileMode)arguments[1]);
                    StartWaiting(Waiting.File);

                    return 0;

                case 0x0063: // fileref_destroy
                    fileReferences.Remove(GetFileReference(arguments[0]));

                    return 0;

                case 0x0064: // fileref_iterate
                    return Iterate(fileReferences, arguments, reference => reference.Id, reference => reference.Rock);

                case 0x0065: // fileref_get_rock
                    return GetFileReference(arguments[0]).Rock;

                case 0x0066: // fileref_delete_file
                    Files.Delete(GetFileReference(arguments[0]).Name);

                    return 0;

                case 0x0067: // fileref_does_file_exist
                    return DoesFileExist(GetFileReference(arguments[0]).Name) ? 1u : 0;

                case 0x0068: // fileref_create_from_fileref
                    return AddFileReference(GetFileReference(arguments[1]).Name, arguments[0], arguments[2]);

                // ---- printing ----

                case 0x0080: // put_char
                    PutCharacter((byte)arguments[0]);

                    return 0;

                case 0x0128: // put_char_uni
                    PutCharacter(arguments[0]);

                    return 0;

                case 0x0081: // put_char_stream
                    GetStream(arguments[0]).Put((byte)arguments[1]);

                    return 0;

                case 0x012B: // put_char_stream_uni
                    GetStream(arguments[0]).Put(arguments[1]);

                    return 0;

                case 0x0082: // put_string
                case 0x0129: // put_string_uni
                    PutText(currentStream, ReadStringObject(arguments[0]));

                    return 0;

                case 0x0083: // put_string_stream
                case 0x012C: // put_string_stream_uni
                    PutText(GetStream(arguments[0]), ReadStringObject(arguments[1]));

                    return 0;

                case 0x0084: // put_buffer
                case 0x012A: // put_buffer_uni
                    PutText(currentStream, ReadCharacters(arguments[0], arguments[1], selector == 0x012A));

                    return 0;

                case 0x0085: // put_buffer_stream
                case 0x012D: // put_buffer_stream_uni
                    PutText(GetStream(arguments[0]), ReadCharacters(arguments[1], arguments[2], selector == 0x012D));

                    return 0;

                case 0x0086: // set_style
                    currentStream?.SetStyle(GetStyle(arguments[0]));

                    return 0;

                case 0x0087: // set_style_stream
                    GetStream(arguments[0]).SetStyle(GetStyle(arguments[1]));

                    return 0;

                case 0x00B0: // stylehint_set
                case 0x00B1: // stylehint_clear
                case 0x00B2: // style_distinguish
                case 0x00B3: // style_measure
                    return 0;

                // ---- reading ----

                case 0x0090: // get_char_stream
                case 0x0130: // get_char_stream_uni
                {
                    int character = GetStream(arguments[0]).Get();

                    return selector == 0x0090 && character > byte.MaxValue ? '?' : (uint)character;
                }

                case 0x0091: // get_line_stream
                case 0x0132: // get_line_stream_uni
                    return ReadLine(GetStream(arguments[0]), arguments[1], arguments[2], selector == 0x0132);

                case 0x0092: // get_buffer_stream
                case 0x0131: // get_buffer_stream_uni
                    return ReadBuffer(GetStream(arguments[0]), arguments[1], arguments[2], selector == 0x0131);

                // ---- letters ----

                case 0x00A0: // char_to_lower
                    return GlkCase.Change(arguments[0], isUpper: false);

                case 0x00A1: // char_to_upper
                    return GlkCase.Change(arguments[0], isUpper: true);

                case 0x0120: // buffer_to_lower_case_uni
                    return ChangeBuffer(arguments, GlkCase.ToLower);

                case 0x0121: // buffer_to_upper_case_uni
                    return ChangeBuffer(arguments, GlkCase.ToUpper);

                case 0x0122: // buffer_to_title_case_uni
                {
                    bool lowersRest = arguments[3] != 0;

                    return ChangeBuffer(arguments, text => GlkCase.ToTitle(text, lowersRest));
                }

                case 0x0123: // buffer_canon_decompose_uni
                    return ChangeBuffer(arguments, text => GlkCase.Normalize(text, NormalizationForm.FormD));

                case 0x0124: // buffer_canon_normalize_uni
                    return ChangeBuffer(arguments, text => GlkCase.Normalize(text, NormalizationForm.FormC));

                // ---- events ----

                case 0x00C0: // select
                    WriteFiles();

                    if (events.TryDequeue(out GlkEvent found))
                    {
                        WriteEvent(arguments[0], found);

                        return 0;
                    }

                    eventAddress = arguments[0];
                    StartWaiting(Waiting.Event);

                    return 0;

                case 0x00C1: // select_poll
                    WriteEvent(arguments[0], TakeOwnEvent());

                    return 0;

                case 0x00D0: // request_line_event
                case 0x0141: // request_line_event_uni
                    RequestLine(GetWindow(arguments[0]), arguments[1], arguments[2], arguments[3], selector == 0x0141);

                    return 0;

                case 0x00D1: // cancel_line_event
                {
                    GlkWindow window = GetWindow(arguments[0]);

                    WriteEvent(arguments[1], window.LineRequest is GlkLineRequest request
                        ? FinishLine(window, request.InitialText, 0)
                        : default);

                    return 0;
                }

                case 0x00D2: // request_char_event
                case 0x0140: // request_char_event_uni
                {
                    GlkWindow window = GetWindow(arguments[0]);

                    window.WantsKey = true;
                    window.WantsUniKey = selector == 0x0140;

                    return 0;
                }

                case 0x00D3: // cancel_char_event
                    GetWindow(arguments[0]).WantsKey = false;

                    return 0;

                case 0x00D6: // request_timer_events
                    TimerInterval = TimeSpan.FromMilliseconds(arguments[0]);

                    return 0;

                case 0x0150: // set_echo_line_event
                    GetWindow(arguments[0]).EchoesLines = arguments[1] != 0;

                    return 0;

                case 0x0151: // set_terminators_line_event
                    GetWindow(arguments[0]).Terminators = ReadCharacters(arguments[1], arguments[2], isUni: true);

                    return 0;

                // ---- dates ----

                case 0x0160: // current_time
                {
                    (long seconds, int microseconds) = GlkClock.Now();

                    WriteTime(arguments[0], seconds, microseconds);

                    return 0;
                }

                case 0x0161: // current_simple_time
                    return (uint)GlkClock.FloorDivide(GlkClock.Now().Seconds, GetFactor(arguments[0]));

                case 0x0168: // time_to_date_utc
                case 0x0169: // time_to_date_local
                {
                    Span<uint> time = stackalloc uint[3];

                    ReadStructure(arguments[0], time);
                    WriteDate(arguments[1], GlkClock.ToDate((long)(((ulong)time[0] << 32) | time[1]), (int)time[2], selector == 0x0169));

                    return 0;
                }

                case 0x016A: // simple_time_to_date_utc
                case 0x016B: // simple_time_to_date_local
                    WriteDate(arguments[2], GlkClock.ToDate((int)arguments[0] * (long)arguments[1], 0, selector == 0x016B));

                    return 0;

                case 0x016C: // date_to_time_utc
                case 0x016D: // date_to_time_local
                {
                    (long seconds, int microseconds) = GlkClock.ToTime(ReadDate(arguments[0]), selector == 0x016D);

                    WriteTime(arguments[1], seconds, microseconds);

                    return 0;
                }

                case 0x016E: // date_to_simple_time_utc
                case 0x016F: // date_to_simple_time_local
                    return (uint)GlkClock.FloorDivide(GlkClock.ToTime(ReadDate(arguments[0]), selector == 0x016F).Seconds,
                        GetFactor(arguments[1]));

                // ---- what isn't here: mouse, pictures, sound, hyperlinks ----

                case 0x00D4 or 0x00D5 or (>= 0x00E0 and <= 0x00EC) or (>= 0x00F0 and <= 0x00FF) or (>= 0x0100 and <= 0x0103):
                    return 0;

                default:
                    throw new GlulxException($"Unknown Glk function 0x{selector:X}.");
            }
        }

        private uint GetGestalt(uint selector, uint argument, uint address, uint length)
        {
            const uint CannotPrint = 0;
            const uint ExactPrint = 2;

            // printable ones, and not the control characters of ASCII and Latin-1
            bool isText = argument is >= 0x20 and < 0x7F or >= 0xA0 and < 0x110000;
            bool isKey = argument >= (uint)GlkKey.F12;

            switch (selector)
            {
                case 0: // Version
                    return GlkVersion;

                case 1: // CharInput
                    return isText || (isKey && Enum.IsDefined((GlkKey)argument)) ? 1u : 0;

                case 2: // LineInput
                    return isText ? 1u : 0;

                case 3: // CharOutput
                    bool isPrinted = isText || argument == '\n';

                    if (address != 0 && length > 0)
                    {
                        WriteReference(address, isPrinted ? 1u : 0);
                    }

                    return isPrinted ? ExactPrint : CannotPrint;

                case 5: // Timer
                case 15: // Unicode
                case 16: // UnicodeNorm
                case 17: // LineInputEcho
                case 18: // LineTerminators
                case 20: // DateTime
                case 22: // ResourceStream
                    return 1;

                case 19: // LineTerminatorKey
                    return argument is (uint)GlkKey.Escape or (>= (uint)GlkKey.F12 and <= (uint)GlkKey.F1) ? 1u : 0;

                default:
                    return 0;
            }
        }

        // ---- objects ----

        /// <summary>The one after a window, stream or file reference, or the first one for zero.</summary>
        private uint Iterate<T>(List<T> all, ReadOnlySpan<uint> arguments, Func<T, uint> getId, Func<T, uint> getRock)
        {
            uint previous = arguments[0];
            int index = previous == 0 ? 0 : all.FindIndex(each => getId(each) == previous) + 1;
            bool isFound = index < all.Count && (previous == 0 || index > 0);

            WriteReference(arguments[1], isFound ? getRock(all[index]) : 0);

            return isFound ? getId(all[index]) : 0;
        }

        private GlkWindow? FindWindow(uint id) => id == 0 ? null : windows.Find(window => window.Id == id);

        private GlkWindow GetWindow(uint id) => FindWindow(id) ?? throw new GlulxException($"There's no window {id}.");

        private GlkStream GetStream(uint id) => FindStream(id) ?? throw new GlulxException($"There's no stream {id}.");

        private GlkFileReference GetFileReference(uint id) =>
            fileReferences.Find(reference => reference.Id == id) ?? throw new GlulxException($"There's no file reference {id}.");

        private uint OpenWindow(uint splitId, uint method, uint size, uint kind, uint rock)
        {
            GlkWindow? split = FindWindow(splitId);

            // The first window takes all the space, and any other one takes some of another's
            bool isPossible = (GlkWindowKind)kind is GlkWindowKind.Blank or GlkWindowKind.TextBuffer or GlkWindowKind.TextGrid &&
                (root == null) == (split == null);

            if (!isPossible)
            {
                return 0;
            }

            GlkWindow window = new(++lastId, rock, (GlkWindowKind)kind, ++lastId) { Glk = this };

            AddWindow(window);

            if (split == null)
            {
                root = window;
            }
            else
            {
                GlkPair? parent = split.Parent;
                GlkPair pair = new(++lastId, ++lastId, split, window, method, size);

                AddWindow(pair);

                split.Parent = pair;
                window.Parent = pair;

                PutInPlace(split, pair, parent);
            }

            ArrangeWindows();

            return window.Id;
        }

        private void AddWindow(GlkWindow window)
        {
            windows.Add(window);
            streams.Add(window.Stream);
        }

        /// <summary>Puts a window where another one is, in a pair or as the root.</summary>
        private void PutInPlace(GlkWindow window, GlkWindow replacement, GlkPair? parent)
        {
            if (parent != null)
            {
                parent.Replace(window, replacement);
            }
            else
            {
                root = replacement;
                replacement.Parent = null;
            }
        }

        private void CloseWindow(GlkWindow window, uint resultAddress)
        {
            WriteCounts(resultAddress, window.Stream);

            GlkPair? pair = window.Parent;

            RemoveWindow(window);

            if (pair == null)
            {
                root = null;

                return;
            }

            PutInPlace(pair, pair.GetSibling(window), pair.Parent);
            ForgetWindow(pair);
            ArrangeWindows();
        }

        private void RemoveWindow(GlkWindow window)
        {
            if (window is GlkPair pair)
            {
                RemoveWindow(pair.First);
                RemoveWindow(pair.Second);
            }

            ForgetWindow(window);
        }

        private void ForgetWindow(GlkWindow window)
        {
            windows.Remove(window);
            ForgetStream(window.Stream);

            foreach (GlkPair pair in windows.OfType<GlkPair>())
            {
                if (pair.Key == window)
                {
                    pair.Key = null;
                }
            }
        }

        private void ForgetStream(GlkStream stream)
        {
            streams.Remove(stream);

            if (currentStream == stream)
            {
                currentStream = null;
            }

            foreach (GlkWindow window in windows)
            {
                if (window.Stream.Echo == stream)
                {
                    window.Stream.Echo = null;
                }
            }
        }

        private uint AddStream(GlkStream stream)
        {
            streams.Add(stream);

            return stream.Id;
        }

        private void CloseStream(GlkStream stream, uint resultAddress)
        {
            if (stream is GlkWindowStream)
            {
                throw new GlulxException("Closing the stream of a window.");
            }

            WriteCounts(resultAddress, stream);
            WriteFile(stream);
            ForgetStream(stream);
        }

        private void WriteCounts(uint address, GlkStream stream) => WriteStructure(address, [stream.ReadCount, stream.WriteCount]);

        private bool DoesFileExist(string name)
        {
            WriteFiles();

            return Files.Read(name) != null;
        }

        private uint OpenFile(uint referenceId, uint mode, uint rock, bool isUni)
        {
            GlkFileReference reference = GetFileReference(referenceId);
            GlkFileMode fileMode = (GlkFileMode)mode;

            // Another stream can have changed it
            WriteFiles();

            byte[]? contents = Files.Read(reference.Name);

            if (contents == null && fileMode == GlkFileMode.Read)
            {
                return 0;
            }

            GlkEncoding encoding = reference.IsText ? GlkEncoding.Utf8 : isUni ? GlkEncoding.Words : GlkEncoding.Bytes;

            return AddStream(new GlkDataStream(++lastId, rock, reference.Name, contents ?? [], encoding, fileMode));
        }

        private uint OpenResource(uint number, uint rock, bool isUni)
        {
            if (machine.Game.FindResource(number) is not DataResource resource)
            {
                return 0;
            }

            GlkEncoding encoding = !isUni ? GlkEncoding.Bytes : resource.IsText ? GlkEncoding.Utf8 : GlkEncoding.Words;

            return AddStream(new GlkDataStream(++lastId, rock, null, resource.Data, encoding, GlkFileMode.Read));
        }

        // ---- text ----

        private static GlkStyle GetStyle(uint style) => style <= (uint)GlkStyle.User2 ? (GlkStyle)style : GlkStyle.Normal;

        private static void PutText(GlkStream? stream, uint[] text)
        {
            if (stream == null)
            {
                return;
            }

            foreach (uint character in text)
            {
                stream.Put(character);
            }
        }

        /// <summary>Reads a string of the game that isn't compressed.</summary>
        private uint[] ReadStringObject(uint address)
        {
            const byte Plain = 0xE0;
            const byte Uni = 0xE2;

            byte kind = memory.ReadByte(address);

            if (kind is not (Plain or Uni))
            {
                throw new GlulxException($"Only strings that aren't compressed can go to Glk: 0x{address:X}.");
            }

            bool isUni = kind == Uni;
            uint start = address + (isUni ? 4u : 1);
            List<uint> text = [];

            for (uint i = 0; ReadCharacter(start, i, isUni) is uint character and not 0; i++)
            {
                text.Add(character);
            }

            return text.ToArray();
        }

        private string ReadString(uint address) => string.Concat(ReadStringObject(address).Select(character => (char)character));

        private uint ReadCharacter(uint address, uint index, bool isUni) =>
            isUni ? memory.ReadWord(address + 4 * index) : memory.ReadByte(address + index);

        private void WriteCharacter(uint address, uint index, uint character, bool isUni)
        {
            if (isUni)
            {
                memory.WriteWord(address + 4 * index, character);
            }
            else
            {
                memory.WriteByte(address + index, character > byte.MaxValue ? (byte)'?' : (byte)character);
            }
        }

        private uint[] ReadCharacters(uint address, uint count, bool isUni)
        {
            if (count > memory.Size)
            {
                throw new GlulxException($"A buffer of {count} characters.");
            }

            uint[] characters = new uint[count];

            for (uint i = 0; i < count; i++)
            {
                characters[i] = ReadCharacter(address, i, isUni);
            }

            return characters;
        }

        /// <summary>Changes the text in a buffer (address, size, length of the text), as far as there's room.</summary>
        /// <returns>The length that it would have with enough room.</returns>
        private uint ChangeBuffer(ReadOnlySpan<uint> arguments, Func<uint[], uint[]> change)
        {
            uint[] changed = change(ReadCharacters(arguments[0], arguments[2], isUni: true));

            for (uint i = 0; i < changed.Length && i < arguments[1]; i++)
            {
                memory.WriteWord(arguments[0] + 4 * i, changed[i]);
            }

            return (uint)changed.Length;
        }

        private uint ReadBuffer(GlkStream stream, uint address, uint length, bool isUni)
        {
            uint count = 0;

            while (count < length && stream.Get() is int character and not GlkStream.End)
            {
                WriteCharacter(address, count, (uint)character, isUni);
                count++;
            }

            return count;
        }

        private uint ReadLine(GlkStream stream, uint address, uint length, bool isUni)
        {
            if (length == 0)
            {
                return 0;
            }

            uint count = 0;

            while (count < length - 1 && stream.Get() is int character and not GlkStream.End)
            {
                WriteCharacter(address, count, (uint)character, isUni);
                count++;

                if (character == '\n')
                {
                    break;
                }
            }

            WriteCharacter(address, count, 0, isUni);

            return count;
        }

        // ---- events ----

        private void RequestLine(GlkWindow window, uint address, uint maxLength, uint initialLength, bool isUni)
        {
            StringBuilder initial = new();

            foreach (uint character in ReadCharacters(address, Math.Min(initialLength, maxLength), isUni))
            {
                initial.Append(Rune.IsValid(character) ? new Rune(character) : Rune.ReplacementChar);
            }

            window.LineRequest = new GlkLineRequest(address, maxLength, isUni, initial.ToString());
        }

        /// <summary>Takes an event that isn't input, which can come at any time. The kind is zero if there's none.</summary>
        private GlkEvent TakeOwnEvent()
        {
            if (events.TryPeek(out GlkEvent first) && first.Type is GlkEvent.Timer or GlkEvent.Arrange)
            {
                return events.Dequeue();
            }

            return default;
        }

        private void WriteEvent(uint address, GlkEvent found) =>
            WriteStructure(address, [found.Type, found.Window, found.Value1, found.Value2]);

        // ---- dates ----

        private static uint GetFactor(uint factor) =>
            factor != 0 ? factor : throw new GlulxException("A time divided by zero.");

        private void WriteTime(uint address, long seconds, int microseconds) =>
            WriteStructure(address, [(uint)(seconds >> 32), (uint)seconds, (uint)microseconds]);

        private void WriteDate(uint address, GlkDate date) => WriteStructure(address,
        [
            (uint)date.Year, (uint)date.Month, (uint)date.Day, (uint)date.Weekday, (uint)date.Hour, (uint)date.Minute, (uint)date.Second,
            (uint)date.Microsecond,
        ]);

        private GlkDate ReadDate(uint address)
        {
            Span<uint> date = stackalloc uint[8];

            ReadStructure(address, date);

            return new GlkDate((int)date[0], (int)date[1], (int)date[2], (int)date[3], (int)date[4], (int)date[5], (int)date[6], (int)date[7]);
        }

        // ---- references ----

        /// <summary>Gives the game a value, at an address, on its stack, or not at all if it passed zero.</summary>
        private void WriteReference(uint address, uint value)
        {
            if (address == StackAddress)
            {
                machine.Push(value);
            }
            else if (address != 0)
            {
                memory.WriteWord(address, value);
            }
        }

        private void WriteStructure(uint address, ReadOnlySpan<uint> fields)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                WriteReference(address is 0 or StackAddress ? address : address + 4 * (uint)i, fields[i]);
            }
        }

        private void ReadStructure(uint address, Span<uint> fields)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                fields[i] = address == StackAddress ? machine.Pop() : memory.ReadWord(address + 4 * (uint)i);
            }
        }
    }
}
