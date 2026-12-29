using System.Text;
using GLR;

// Plays a game in the console. Commands can also be piped in, for tests.
if (args.Length == 0)
{
    Console.WriteLine("Usage: GLR.ConsoleApp <story.ulx or .gblorb> [--seed <number>] [--stats] [--interpret]");

    return 1;
}

Console.OutputEncoding = Encoding.UTF8;

bool showsStats = args.Contains("--stats");
int seedIndex = Array.IndexOf(args, "--seed");

GlulxMachine machine = new(GlulxGame.Load(args[0]), args.Contains("--interpret") ? ExecutionMode.Interpret : ExecutionMode.Automatic);

machine.Glk.Files = new FolderFiles(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);

if (seedIndex >= 0)
{
    machine.SeedRandom(uint.Parse(args[seedIndex + 1]));
}

string status = "";

while (true)
{
    long before = machine.InstructionCount;
    long start = System.Diagnostics.Stopwatch.GetTimestamp();

    StopReason reason;

    try
    {
        reason = machine.Run();
    }
    catch (GlulxException exception)
    {
        ShowWindows();
        Console.WriteLine($"\n[{exception.Message}]");

        return 2;
    }

    TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);

    ShowWindows();

    if (showsStats)
    {
        Console.Write($"\n[{machine.InstructionCount - before:N0} instructions, {elapsed.TotalMilliseconds:N1} ms]\n");
    }

    if (reason == StopReason.Finished)
    {
        return 0;
    }

    string? line = Console.ReadLine();

    if (line == null)
    {
        return 0;
    }

    if (Console.IsInputRedirected)
    {
        Console.WriteLine(line);
    }

    if (reason == StopReason.File)
    {
        SendFile(line);
    }
    else if (machine.Glk.InputWindow is { WantsLine: true })
    {
        machine.Glk.SendLine(line);
    }
    else if (machine.Glk.InputWindow is { WantsKey: true })
    {
        if (line == "")
        {
            machine.Glk.SendKey(GlkKey.Return);
        }
        else
        {
            machine.Glk.SendKey(line.EnumerateRunes().First());
        }
    }
    else
    {
        machine.Glk.SendTimer();
    }
}

void SendFile(string line)
{
    GlkFileRequest request = machine.Glk.FileRequest!;

    machine.Glk.SendFile(line == "" ? null : Path.ChangeExtension(line, Glk.GetExtension(request.Usage)));
}

void ShowWindows()
{
    foreach (GlkWindow window in machine.Glk.Windows)
    {
        if (window.Kind == GlkWindowKind.TextGrid)
        {
            string shown = string.Join('\n', Enumerable.Range(0, window.Height).Select(window.GetLineText));

            if (shown != status)
            {
                status = shown;
                Console.WriteLine($"\n[{shown}]");
            }
        }
        else
        {
            // The console has shown what the player typed
            Console.Write(string.Concat(window.Text.Where(run => run.Style != GlkStyle.Input).Select(run => run.Text)));
        }
    }

    if (machine.Glk.FileRequest is GlkFileRequest request)
    {
        Console.Write($"\n[Name of a file to {(request.Mode == GlkFileMode.Read ? "read" : "write")} ({request.Usage}):] ");
    }
}
