# GLR

A .NET library that runs [Glulx](https://eblong.com/zarf/glulx/) interactive fiction, such as large games made with Inform 7. It has no
user interface: the game's windows are text for your program to show, and your program gives it the player's input.

```csharp
GlulxGame game = GlulxGame.Load("story.gblorb");
GlulxMachine machine = new(game);

while (machine.Run() == StopReason.Input)
{
    foreach (GlkWindow window in machine.Glk.Windows.Where(window => window.Kind == GlkWindowKind.TextBuffer))
    {
        foreach (GlkRun run in window.Text)
        {
            Console.Write(run.Text);
        }
    }

    machine.Glk.SendLine(Console.ReadLine() ?? "");
}
```

- A `GlulxGame` is the story, and can be shared by any number of machines, also on different threads.
- `Run` returns when the game waits for input, wants the player to choose a file, is over, or has run as many instructions as you allow.
- A game's files are kept in memory, unless you set `machine.Glk.Files`, for example to `new FolderFiles(folder)`.
- Functions that are called often are compiled to .NET code in the background, once for all machines of a game. Where .NET can't do that,
  the game is interpreted.
- `Capture` takes a snapshot of a machine, and `Restore` sets it or another machine of the same game to it, for example to try something out
  in a copy. Snapshots share what didn't change, so they are quick and small.
- `MachineState.ToBytes` and `FromBytes` keep a snapshot in a file, to go on in another run of the program exactly where it was.
- `Glk.TextPrinted` is called for each character printed, and `GetCalls` then tells which functions of the game are running, to find out what
  printed it. With `TracesCalls`, it also tells which of them were called since a snapshot was restored.
- `SeedRandom` makes the random numbers the same each time, for tests.

`GLR.ConsoleApp` plays a game in the console:

```
dotnet run -c Release --project GLR.ConsoleApp -- story.gblorb
```

## What it supports

Glulx 3.1.3, including floating point and accelerated functions, and Glk 0.7.6 without graphics, sound, mouse and hyperlinks. Stories can
be `.ulx` or Blorb files. Saved games are in the usual Quetzal format.

## License

MIT. The accelerated functions follow [Glulxe](https://github.com/erkyrath/glulxe) by Andrew Plotkin (MIT).
