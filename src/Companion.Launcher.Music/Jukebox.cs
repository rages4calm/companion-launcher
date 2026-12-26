using System.Diagnostics;
using System.Text.Json;
using Companion.Launcher.Core;

namespace Companion.Launcher.Music;

/// <summary>
/// A game whose own music the launcher can play live (0.13.0): the Jukebox page. The game's executable has a mode that
/// renders a track from the player's own game data and writes it as raw PCM to standard output, so nothing is ever cached
/// on disk or shipped. The protocol (the kit speaks it; the game implements it):
/// <list type="bullet">
/// <item>The launcher starts <see cref="JukeboxProcess"/> with standard input, output and error redirected, then writes
/// <c>rate &lt;hz&gt;</c> and <c>play &lt;track&gt;</c>, one command per line.</item>
/// <item>The game writes signed 16-bit little-endian PCM, <see cref="JukeboxChannels"/> channels interleaved, at that rate
/// to standard output, rendering ahead until the pipe is full: the pipe paces it, about real time.</item>
/// <item>Events are JSON lines on standard error: <c>{"loop":16,"n":1}</c> each time the track loops,
/// <c>{"ended":16}</c> when a track with no loop finishes, after which the game exits with 0. Other lines are kept for diagnostics.</item>
/// <item>The launcher writes <c>quit</c> and closes standard input to stop; the game exits at end of input. A new track is
/// a new process, so no old music is left in the pipe. Exit code 2 with a reason as the last line of standard error means
/// the game data is wrong (for example, not the supported ROM).</item>
/// </list>
/// </summary>
public interface IJukeboxGame
{
    /// <summary>The tracks to offer, by the number the game's <c>play</c> command takes.</summary>
    IReadOnlyList<MusicTrack> JukeboxTracks { get; }

    /// <summary>
    /// The process that streams a track, for this profile; the kit adds the redirects. Null when the jukebox cannot
    /// play yet; <see cref="JukeboxUnavailableReason"/> then says why (for example, the ROM is not chosen).
    /// </summary>
    ProcessStartInfo? JukeboxProcess(ProfileDescriptor profile);

    string? JukeboxUnavailableReason(ProfileDescriptor profile) => null;

    /// <summary>Output sample rate asked for with <c>rate</c>. SNES music is 32000.</summary>
    int JukeboxSampleRate => 32000;

    int JukeboxChannels => 2;

    /// <summary>How many times a looping track plays before In order or Shuffle fades it out and moves on.</summary>
    int JukeboxLoops => 2;
}

public enum JukeboxMode { One, InOrder, Repeat, Shuffle }

public enum JukeboxState { Stopped, Starting, Playing, Fading, Failed }

/// <summary>
/// Plays an <see cref="IJukeboxGame"/>'s tracks through an <see cref="IPcmStreamOutput"/>: one process per track, a reader
/// that keeps about <see cref="Lead"/> of sound queued (so stop and skip answer within that), modes, a two-second fade
/// before moving on, and volume. Events are raised on worker threads: shells marshal them to the UI.
/// </summary>
public sealed class JukeboxPlayer : IDisposable
{
    private readonly IJukeboxGame game;
    private readonly ProfileDescriptor profile;
    private readonly IPcmStreamOutput output;
    private readonly object gate = new();
    private readonly Random random;
    private Session? session;
    private int generation;
    private List<int> shuffleBag = new();
    private double volume = 0.8;

    public JukeboxPlayer(IJukeboxGame game, ProfileDescriptor profile, IPcmStreamOutput output, int? seed = null)
    {
        this.game = game;
        this.profile = profile;
        this.output = output;
        random = seed is { } fixedSeed ? new Random(fixedSeed) : new Random();
    }

    /// <summary>How much sound is kept queued ahead. Smaller answers faster; larger survives a busy machine.</summary>
    public TimeSpan Lead { get; init; } = TimeSpan.FromMilliseconds(150);
    public TimeSpan FadeLength { get; init; } = TimeSpan.FromSeconds(2);

    public JukeboxMode Mode { get; set; } = JukeboxMode.InOrder;
    public double Volume { get => volume; set => volume = Math.Clamp(value, 0, 1); }
    public JukeboxState State { get; private set; } = JukeboxState.Stopped;
    public MusicTrack? Current { get; private set; }
    /// <summary>Why the last play failed, in the game's words when it gave some.</summary>
    public string? Problem { get; private set; }
    /// <summary>How far into the current track the player is (what has been heard, not what is queued).</summary>
    public TimeSpan Position
    {
        get
        {
            var current = session;
            if (current is null) return TimeSpan.Zero;
            var heard = Math.Max(0, current.BytesPut - output.QueuedBytes);
            return TimeSpan.FromSeconds(heard / (double)(game.JukeboxSampleRate * game.JukeboxChannels * 2));
        }
    }
    /// <summary>The loudness (peak, 0 to 1) of the latest sound fed: about <see cref="Lead"/> ahead of what is heard,
    /// close enough for a meter. 0 when stopped.</summary>
    public double Level { get => State is JukeboxState.Playing or JukeboxState.Fading ? level : 0; private set => level = value; }
    private volatile float levelBits;
    private double level { get => levelBits; set => levelBits = (float)value; }

    /// <summary>Lines the game wrote that were not events (kept for the diagnostics copy).</summary>
    public IReadOnlyList<string> Diagnostics => diagnostics;
    private readonly List<string> diagnostics = new();

    /// <summary>Raised on a worker thread whenever State, Current or Problem changes.</summary>
    public event Action? Changed;

    public void Play(MusicTrack track)
    {
        int ticket;
        lock (gate)
        {
            StopSession();
            ticket = ++generation;
            Current = track;
            Problem = null;
            State = JukeboxState.Starting;
        }
        Changed?.Invoke();
        if (game.JukeboxProcess(profile) is not { } start)
        {
            Fail(ticket, game.JukeboxUnavailableReason(profile) ?? Tr("The jukebox cannot play yet."));
            return;
        }
        if (!output.Open(game.JukeboxSampleRate, game.JukeboxChannels))
        {
            Fail(ticket, Tr("No sound device is available for music."));
            return;
        }
        output.Clear();
        start.UseShellExecute = false;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.CreateNoWindow = true;
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException(Tr("The game did not start.")); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Fail(ticket, TrF($"The game could not be started for the jukebox: {error.Message}"));
            return;
        }
        var current = new Session(process, ticket, track);
        lock (gate)
        {
            if (ticket != generation) { current.Kill(); return; }
            session = current;
            State = JukeboxState.Playing;
        }
        try
        {
            process.StandardInput.WriteLine("rate " + game.JukeboxSampleRate);
            process.StandardInput.WriteLine("play " + track.Number);
            process.StandardInput.Flush();
        }
        catch (IOException) { }
        current.Reader = new Thread(() => Pump(current)) { IsBackground = true, Name = "Jukebox PCM" };
        current.Events = new Thread(() => ReadEvents(current)) { IsBackground = true, Name = "Jukebox events" };
        current.Reader.Start();
        current.Events.Start();
        Changed?.Invoke();
    }

    public void Stop()
    {
        lock (gate)
        {
            generation++;
            StopSession();
            State = JukeboxState.Stopped;
        }
        output.Clear();
        Changed?.Invoke();
    }

    /// <summary>The next track for the mode (In order wraps; Shuffle plays every track once before repeating).</summary>
    public MusicTrack? NextTrack(MusicTrack? after)
    {
        var tracks = game.JukeboxTracks;
        if (tracks.Count == 0) return null;
        switch (Mode)
        {
            case JukeboxMode.One: return null;
            case JukeboxMode.Repeat: return after ?? tracks[0];
            case JukeboxMode.Shuffle:
                if (shuffleBag.Count == 0) shuffleBag = Enumerable.Range(0, tracks.Count).OrderBy(_ => random.Next()).ToList();
                if (after is not null && shuffleBag.Count > 1 && tracks[shuffleBag[0]].Number == after.Number) (shuffleBag[0], shuffleBag[^1]) = (shuffleBag[^1], shuffleBag[0]);
                var pick = tracks[shuffleBag[0]];
                shuffleBag.RemoveAt(0);
                return pick;
            default:
                var index = after is null ? -1 : tracks.ToList().FindIndex(track => track.Number == after.Number);
                return tracks[(index + 1) % tracks.Count];
        }
    }

    private void Pump(Session current)
    {
        var bytesPerSecond = game.JukeboxSampleRate * game.JukeboxChannels * 2;
        var lead = (int)(bytesPerSecond * Lead.TotalSeconds);
        var fadeBytes = Math.Max(1, (long)(bytesPerSecond * FadeLength.TotalSeconds));
        var buffer = new byte[Math.Max(4096, lead / 2) & ~3];
        var stream = current.Process.StandardOutput.BaseStream;
        var carry = 0;   // a read can end mid-sample
        try
        {
            while (current.Alive)
            {
                if (output.QueuedBytes > lead) { Thread.Sleep(10); continue; }
                var read = stream.Read(buffer, carry, buffer.Length - carry);
                if (read <= 0) break;
                var total = carry + read;
                var whole = total & ~3;
                if (!current.Alive) break;
                var finished = Scale(current, buffer.AsSpan(0, whole), fadeBytes);
                Level = Peak(buffer.AsSpan(0, whole));
                lock (gate)
                {
                    if (!current.Alive) break;
                    output.Put(buffer.AsSpan(0, whole));
                    current.BytesPut += whole;
                }
                carry = total - whole;
                if (carry > 0) Buffer.BlockCopy(buffer, whole, buffer, 0, carry);
                if (finished) { Advance(current); return; }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException) { }
        // The game stopped writing: let what is queued play out, then report why.
        if (!current.Alive) return;
        current.Process.WaitForExit(2000);
        var code = current.Process.HasExited ? current.Process.ExitCode : 0;
        current.Events?.Join(1000);
        if (code != 0)
        {
            var reason = current.LastLine is { Length: > 0 } line ? line : TrF($"The game's jukebox stopped (exit code {code}).");
            Fail(current.Ticket, reason);
        }
        else Advance(current);   // the game finished the track (Repeat plays it again)
    }

    private static double Peak(ReadOnlySpan<byte> pcm)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm);
        var peak = 0;
        for (var i = 0; i < samples.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)samples[i]));
        return peak / 32768.0;
    }

    /// <summary>Applies volume and, once a fade has begun, the fade. True when the fade has reached silence.</summary>
    private bool Scale(Session current, Span<byte> pcm, long fadeBytes)
    {
        var level = volume;
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm);
        if (current.FadeFrom is not { } start)
        {
            if (level >= 0.999) return false;
            for (var i = 0; i < samples.Length; i++) samples[i] = (short)(samples[i] * level);
            return false;
        }
        var position = current.BytesPut;
        for (var i = 0; i < samples.Length; i++)
        {
            var left = Math.Clamp(1 - (position + i * 2 - start) / (double)fadeBytes, 0, 1);
            samples[i] = (short)(samples[i] * level * left * left);   // eases out, from the set volume
        }
        return position + pcm.Length - start >= fadeBytes;
    }

    private void ReadEvents(Session current)
    {
        try
        {
            string? line;
            while ((line = current.Process.StandardError.ReadLine()) is not null)
            {
                if (!current.Alive) return;
                var text = line.Trim();
                if (text.StartsWith('{'))
                {
                    try
                    {
                        using var json = JsonDocument.Parse(text);
                        var root = json.RootElement;
                        if (root.TryGetProperty("loop", out _) && root.TryGetProperty("n", out var n) && n.TryGetInt32(out var loops)) { OnLoop(current, loops); continue; }
                        if (root.TryGetProperty("ended", out _)) { current.Ended = true; continue; }
                    }
                    catch (JsonException) { }
                }
                lock (diagnostics)
                {
                    diagnostics.Add(text);
                    if (diagnostics.Count > 200) diagnostics.RemoveAt(0);
                }
                if (text.Length > 0) current.LastLine = text;
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void OnLoop(Session current, int loops)
    {
        if (Mode == JukeboxMode.Repeat || loops < Math.Max(1, game.JukeboxLoops) || current.FadeFrom is not null) return;
        current.FadeFrom = current.BytesPut;   // the fade starts with the next PCM read
        lock (gate) { if (current.Ticket == generation) State = JukeboxState.Fading; }
        Changed?.Invoke();
    }

    private void Advance(Session current)
    {
        MusicTrack? next;
        lock (gate)
        {
            if (current.Ticket != generation) return;
            next = NextTrack(current.Track);
        }
        if (next is null) { Stop(); return; }
        // Play() clears the output, which would cut this track's last moments: let them be heard first.
        var deadline = Environment.TickCount64 + 1000;
        while (output.QueuedBytes > 0 && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(10);
            lock (gate) { if (current.Ticket != generation) return; }   // the player chose something else meanwhile
        }
        Play(next);
    }

    private void Fail(int ticket, string reason)
    {
        lock (gate)
        {
            if (ticket != generation) return;
            StopSession();
            Problem = reason;
            State = JukeboxState.Failed;
        }
        Changed?.Invoke();
    }

    private void StopSession()
    {
        session?.Kill();
        session = null;
    }

    /// <summary>Stops the music. The output is the caller's and stays open.</summary>
    public void Dispose() => Stop();

    private sealed class Session(Process process, int ticket, MusicTrack track)
    {
        public Process Process { get; } = process;
        public int Ticket { get; } = ticket;
        public MusicTrack Track { get; } = track;
        public volatile bool Alive = true;
        public long BytesPut;
        public long? FadeFrom;
        public volatile bool Ended;
        public string? LastLine;
        public Thread? Reader;
        public Thread? Events;

        public void Kill()
        {
            Alive = false;
            try
            {
                if (Process.HasExited) return;
                try
                {
                    Process.StandardInput.WriteLine("quit");
                    Process.StandardInput.Close();
                }
                catch (IOException) { }
            }
            catch (InvalidOperationException) { return; }
            // Never block the caller (often the UI): a game that does not quit within a second is ended.
            _ = Task.Run(async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try { await Process.WaitForExitAsync(timeout.Token); }
                    catch (OperationCanceledException) { Process.Kill(entireProcessTree: true); }
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { Process.Dispose(); }
            });
        }
    }
}
