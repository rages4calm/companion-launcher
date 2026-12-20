using System.Text.Json;

// A synthetic process fixture, not a game. It exercises argument boundaries, profile isolation and cancellation.
if (args.Length > 0 && args[0] == "--wait")
{
    if (args.Length > 1) File.WriteAllText(args[1], Environment.ProcessId.ToString());
    await Task.Delay(TimeSpan.FromSeconds(60));
    return 0;
}
if (args.Contains("--jukebox")) return Jukebox(args);
var receipt = Array.IndexOf(args, "--receipt");
if (receipt < 0 || receipt + 1 >= args.Length) return 2;
var output = Path.GetFullPath(args[receipt + 1]);
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, JsonSerializer.Serialize(new { arguments = args, workingDirectory = Environment.CurrentDirectory, marker = Environment.GetEnvironmentVariable("COMPANION_TEST_MARKER") }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Synthetic engine run completed.");
Console.Error.WriteLine("Synthetic diagnostic channel.");
return args.Contains("--fail") ? 7 : 0;

// The jukebox protocol (IJukeboxGame), with a synthetic tone in place of music: `rate <hz>` then `play <n>` on standard
// input; s16 stereo PCM on standard output; {"loop":n,"n":k} each time the track loops (every 0.4 s), or with --no-loop
// {"ended":n} and exit after one pass. --wrong-data refuses with exit code 2 and a reason. Ends at "quit" or end of input.
static int Jukebox(string[] args)
{
    if (args.Contains("--wrong-data")) { Console.Error.WriteLine("This is not the supported game data."); return 2; }
    var rate = 32000;
    var track = -1;
    var quit = false;
    var gate = new object();
    var commands = new Thread(() =>
    {
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            lock (gate)
            {
                if (parts is ["rate", var hz] && int.TryParse(hz, out var value)) rate = value;
                else if (parts is ["play", var number] && int.TryParse(number, out var value2)) { track = value2; Monitor.PulseAll(gate); }
                else if (parts is ["quit"]) break;
            }
        }
        lock (gate) { quit = true; Monitor.PulseAll(gate); }
    }) { IsBackground = true };
    commands.Start();
    lock (gate) { while (track < 0 && !quit) Monitor.Wait(gate); }
    var output = Console.OpenStandardOutput();
    var frame = new byte[4];
    var buffer = new byte[4096];
    long written = 0;
    var loop = 0;
    try
    {
        while (true)
        {
            int playing, hz;
            lock (gate) { if (quit) return 0; playing = track; hz = rate; }
            var loopFrames = hz * 2 / 5;
            var tone = 220.0 * (1 + playing % 4);
            for (var i = 0; i < buffer.Length; i += 4)
            {
                var sample = (short)(Math.Sin(2 * Math.PI * tone * written / hz) * 9000);
                BitConverter.TryWriteBytes(frame, sample);
                buffer[i] = buffer[i + 2] = frame[0];
                buffer[i + 1] = buffer[i + 3] = frame[1];
                written++;
                if (written % loopFrames == 0)
                {
                    loop++;
                    output.Write(buffer, 0, i + 4);
                    output.Flush();
                    if (args.Contains("--no-loop")) { Console.Error.WriteLine($"{{\"ended\":{playing}}}"); return 0; }
                    Console.Error.WriteLine($"{{\"loop\":{playing},\"n\":{loop}}}");
                    goto next;
                }
            }
            output.Write(buffer, 0, buffer.Length);
            next:;
        }
    }
    catch (IOException) { return 0; }   // the launcher closed the pipe
}
