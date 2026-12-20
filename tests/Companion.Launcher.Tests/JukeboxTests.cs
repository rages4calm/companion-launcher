using System.Diagnostics;
using Companion.Launcher.Core;
using Companion.Launcher.Music;

/// <summary>0.13.0: the jukebox, against the synthetic engine's --jukebox mode (a tone, never music).</summary>
static class JukeboxTests
{
    public static int Run(string engine)
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        bool WaitFor(Func<bool> condition, int milliseconds = 8000)
        {
            var clock = Stopwatch.StartNew();
            while (!condition()) { if (clock.ElapsedMilliseconds > milliseconds) return false; Thread.Sleep(10); }
            return true;
        }
        var profile = new ProfileDescriptor("original", "Original", "original");

        // ---- Streams PCM, kept near the lead (not the whole track), audible, and paced by the pipe.
        var output = new HearingOutput();
        var game = new ToneJukebox(engine);
        var player = new JukeboxPlayer(game, profile, output) { Mode = JukeboxMode.Repeat, Volume = 1 };
        player.Play(game.JukeboxTracks[0]);
        Check(WaitFor(() => output.Total > 32000 * 4 / 2), "the jukebox streams the game's PCM");
        Check(player.State == JukeboxState.Playing && player.Current?.Number == 1, "it reports the track as playing");
        Check(output.Format == (32000, 2), "the output is opened for 32 kHz stereo");
        Check(output.Peak > 8000, "the stream carries the sound (16-bit samples, not noise or silence)");
        Thread.Sleep(600);
        Check(output.QueuedBytes <= 32000 * 4 * 250 / 1000, $"only about the lead is queued ahead ({output.QueuedBytes} bytes)");
        var clock = Stopwatch.StartNew();
        var before = output.Total;
        Thread.Sleep(1000);
        var rate = (output.Total - before) / clock.Elapsed.TotalSeconds;
        Check(rate > 32000 * 4 * 0.7 && rate < 32000 * 4 * 1.4, $"it is fed at about real time ({rate:0} bytes/s), not as fast as the game renders");
        Check(player.Position > TimeSpan.FromSeconds(1), "the time counts up as the music is heard");
        Check(player.Level > 0.2, "the meter has a level while playing");
        Check(player.State == JukeboxState.Playing && player.Current?.Number == 1, "Repeat keeps a looping track going past its loops");

        // ---- Volume scales the samples.
        player.Volume = 0.25;
        output.ResetPeak();
        Thread.Sleep(500);
        Check(output.Peak < 9000 * 0.3 && output.Peak > 9000 * 0.15, $"the volume scales the music ({output.Peak})");
        player.Volume = 1;

        // ---- Stop answers at once and leaves nothing running.
        clock.Restart();
        player.Stop();
        Check(clock.ElapsedMilliseconds < 200, $"Stop does not block ({clock.ElapsedMilliseconds} ms)");
        Check(output.QueuedBytes == 0 && player.State == JukeboxState.Stopped && player.Level == 0, "Stop clears what was queued");
        var after = output.Total;
        Thread.Sleep(300);
        Check(output.Total == after, "nothing is fed after Stop");

        // ---- In order: after its loops, a track fades out and the next one starts.
        player.Mode = JukeboxMode.InOrder;
        player.Play(game.JukeboxTracks[0]);
        Check(WaitFor(() => player.State == JukeboxState.Fading), "after two loops the track fades");
        Check(WaitFor(() => player.Current?.Number == 2 && player.State == JukeboxState.Playing), "then the next track plays");
        player.Play(game.JukeboxTracks[^1]);
        Check(WaitFor(() => player.Current?.Number == 1, 12000), "In order wraps from the last track to the first");
        player.Stop();

        // ---- A track with no loop ends; Play one stops there.
        var once = new ToneJukebox(engine, "--no-loop");
        var single = new JukeboxPlayer(once, profile, output) { Mode = JukeboxMode.One };
        single.Play(once.JukeboxTracks[1]);
        Check(WaitFor(() => single.State == JukeboxState.Stopped), "Play one stops when the track ends");
        Check(single.Problem is null, "an ended track is not a failure");
        single.Mode = JukeboxMode.Repeat;
        single.Play(once.JukeboxTracks[1]);
        Check(WaitFor(() => single.Diagnostics.Count == 0 && output.Starts >= 2) && WaitFor(() => output.Total > 0), "Repeat starts an ended track again");
        var starts = output.Starts;
        Check(WaitFor(() => output.Starts > starts + 1), "and again");
        single.Stop();

        // ---- Shuffle plays every track once before any twice, never the same one back to back.
        var shuffle = new JukeboxPlayer(game, profile, output, seed: 7) { Mode = JukeboxMode.Shuffle };
        var drawn = Enumerable.Range(0, game.JukeboxTracks.Count).Select(_ => shuffle.NextTrack(null)!.Number).ToList();
        Check(drawn.Distinct().Count() == game.JukeboxTracks.Count, "Shuffle deals every track once per round");
        MusicTrack? previous = null;
        var repeats = 0;
        for (var i = 0; i < 40; i++) { var pick = shuffle.NextTrack(previous)!; if (pick.Number == previous?.Number) repeats++; previous = pick; }
        Check(repeats == 0, "Shuffle never plays one track twice in a row");
        var order = new JukeboxPlayer(game, profile, output) { Mode = JukeboxMode.InOrder };
        Check(order.NextTrack(null)!.Number == 1 && order.NextTrack(game.JukeboxTracks[1])!.Number == 3 && order.NextTrack(game.JukeboxTracks[^1])!.Number == 1, "In order walks the list and wraps");

        // ---- The game refuses the data: the reason is shown, nothing plays.
        var wrong = new ToneJukebox(engine, "--wrong-data");
        var refused = new JukeboxPlayer(wrong, profile, output);
        refused.Play(wrong.JukeboxTracks[0]);
        Check(WaitFor(() => refused.State == JukeboxState.Failed), "a refusal fails the play");
        Check(refused.Problem == "This is not the supported game data.", "with the game's own reason: " + refused.Problem);

        // ---- No process yet (no ROM chosen) and no sound device are both explained.
        var unready = new JukeboxPlayer(new ToneJukebox(null), profile, output);
        unready.Play(game.JukeboxTracks[0]);
        Check(unready.State == JukeboxState.Failed && unready.Problem == "Choose the game file first.", "an unready game says why");
        var deaf = new JukeboxPlayer(game, profile, new HearingOutput { Opens = false });
        deaf.Play(game.JukeboxTracks[0]);
        Check(deaf.State == JukeboxState.Failed && deaf.Problem!.Contains("sound device"), "no sound device is explained");

        // ---- Preferences keep the mode and volume.
        var preferences = new LauncherPreferences { JukeboxMode = "Shuffle", JukeboxVolume = 0.4 };
        var folder = Path.Combine(Path.GetTempPath(), "companion-jukebox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            preferences.Save(folder);
            var loaded = LauncherPreferences.Load(folder);
            Check(loaded.JukeboxMode == "Shuffle" && loaded.JukeboxVolume == 0.4 && new LauncherPreferences().JukeboxMode == "InOrder", "the jukebox's mode and volume are remembered");
        }
        finally { Directory.Delete(folder, true); }

        Thread.Sleep(1200);   // stopped engines are ended in the background within a second
        Check(Process.GetProcessesByName("SampleEngine").All(process => { try { return process.StartTime < startedAt; } catch (Exception) { return true; } }), "no jukebox process is left running");
        return checks;
    }

    static readonly DateTime startedAt = DateTime.Now;
}

/// <summary>Synthetic tracks played by the engine fixture's --jukebox mode.</summary>
sealed class ToneJukebox(string? engine, params string[] extra) : IJukeboxGame
{
    public IReadOnlyList<MusicTrack> JukeboxTracks { get; } = [new(1, "First tone", "Test"), new(2, "Second tone"), new(3, "Third tone"), new(4, "Fourth tone")];
    public ProcessStartInfo? JukeboxProcess(ProfileDescriptor profile)
    {
        if (engine is null) return null;
        var start = new ProcessStartInfo(engine) { ArgumentList = { "--jukebox" } };
        foreach (var argument in extra) start.ArgumentList.Add(argument);
        return start;
    }
    public string? JukeboxUnavailableReason(ProfileDescriptor profile) => "Choose the game file first.";
}

/// <summary>A sound device that hears what it is given in real time, so the feeder's pacing is real.</summary>
sealed class HearingOutput : IPcmStreamOutput
{
    private readonly object gate = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long queued;
    private double heardAt;
    private int bytesPerSecond = 128000;
    public bool Opens { get; init; } = true;
    public (int Rate, int Channels) Format { get; private set; }
    public long Total { get { lock (gate) return total; } }
    private long total;
    public int Peak { get; private set; }
    public int Starts { get; private set; }
    public void ResetPeak() => Peak = 0;

    public bool Open(int sampleRate, int channels)
    {
        if (!Opens) return false;
        Format = (sampleRate, channels);
        bytesPerSecond = sampleRate * channels * 2;
        Starts++;
        return true;
    }

    private void Hear()
    {
        var now = clock.Elapsed.TotalSeconds;
        queued = Math.Max(0, queued - (long)((now - heardAt) * bytesPerSecond));
        heardAt = now;
    }

    public int QueuedBytes { get { lock (gate) { Hear(); return (int)queued; } } }

    public void Put(ReadOnlySpan<byte> pcm)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm);
        var peak = 0;
        foreach (var sample in samples) peak = Math.Max(peak, Math.Abs((int)sample));
        lock (gate) { Hear(); queued += pcm.Length; total += pcm.Length; Peak = Math.Max(Peak, peak); }
    }

    public void Clear() { lock (gate) { Hear(); queued = 0; } }
    public void Dispose() { }
}
