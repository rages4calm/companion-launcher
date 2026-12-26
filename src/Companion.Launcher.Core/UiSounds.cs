using System.Text;
using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>The moments the launcher can make a sound for.</summary>
public enum UiSound
{
    /// <summary>Focus moved with a controller.</summary>
    Move,
    /// <summary>A button was pressed or a choice confirmed.</summary>
    Accept,
    /// <summary>Backed out (controller B / Circle, or Escape).</summary>
    Back,
    /// <summary>Changed page.</summary>
    Page,
    /// <summary>Play: the game is starting.</summary>
    Launch,
    /// <summary>Something was refused (a setting the game rejected, Play while not ready).</summary>
    Error,
}

/// <summary>
/// The game's own interface sounds: paths to 16-bit PCM WAV files shipped beside the launcher (never in source
/// control). Any left out use the launcher's built-in sound for that moment. Use <see cref="Silent"/> to turn one off.
/// </summary>
public sealed record UiSoundFiles
{
    /// <summary>Put this in a field to make that moment silent instead of using the built-in sound.</summary>
    public const string Silent = "none";

    public string? Move { get; init; }
    public string? Accept { get; init; }
    public string? Back { get; init; }
    public string? Page { get; init; }
    public string? Launch { get; init; }
    public string? Error { get; init; }

    public string? For(UiSound sound) => sound switch
    {
        UiSound.Move => Move, UiSound.Accept => Accept, UiSound.Back => Back,
        UiSound.Page => Page, UiSound.Launch => Launch, _ => Error,
    };
}

/// <summary>Mono or stereo 16-bit PCM, ready for any output.</summary>
public sealed record UiSoundClip(short[] Samples, int Channels, int SampleRate)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(Samples.Length / (double)Math.Max(1, Channels) / Math.Max(1, SampleRate));

    /// <summary>The clip as a complete RIFF WAV file (what System.Media.SoundPlayer plays).</summary>
    public byte[] ToWave()
    {
        var data = Samples.Length * 2;
        using var stream = new MemoryStream(44 + data);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8); writer.Write(36 + data); writer.Write("WAVE"u8);
        writer.Write("fmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)Channels);
        writer.Write(SampleRate); writer.Write(SampleRate * Channels * 2); writer.Write((short)(Channels * 2)); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(data);
        foreach (var sample in Samples) writer.Write(sample);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>The samples as little-endian bytes (what SDL3's SDL_AUDIO_S16LE stream takes).</summary>
    public byte[] ToPcmBytes()
    {
        var bytes = new byte[Samples.Length * 2];
        for (var i = 0; i < Samples.Length; i++) { bytes[2 * i] = (byte)Samples[i]; bytes[2 * i + 1] = (byte)(Samples[i] >> 8); }
        return bytes;
    }
}

/// <summary>
/// Builds the launcher's interface sounds: the game's WAV where it supplied one, otherwise a short built-in sound
/// synthesized here (so the kit ships no audio files), scaled to the volume. Pure data: playing belongs to each shell.
/// </summary>
public static class UiSoundBank
{
    public const int SampleRate = 44100;

    /// <summary>The clip for a moment, or null when it is silent (volume 0, or the game set it to <see cref="UiSoundFiles.Silent"/>).</summary>
    public static UiSoundClip? Clip(UiSound sound, UiSoundFiles? files, double volume)
    {
        volume = Math.Clamp(volume, 0, 1);
        if (volume <= 0) return null;
        var path = files?.For(sound);
        if (string.Equals(path, UiSoundFiles.Silent, StringComparison.OrdinalIgnoreCase)) return null;
        UiSoundClip? clip = null;
        if (!string.IsNullOrWhiteSpace(path))
            try { clip = ReadWave(File.ReadAllBytes(path)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { clip = null; }
        clip ??= Synthesize(sound);
        return Scale(clip, volume);
    }

    /// <summary>Reads a 16-bit PCM WAV (mono or stereo). Returns null for anything else, which falls back to the built-in sound.</summary>
    public static UiSoundClip? ReadWave(byte[] wave)
    {
        if (wave.Length < 44 || Encoding.ASCII.GetString(wave, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wave, 8, 4) != "WAVE") return null;
        int? channels = null, rate = null, bits = null, format = null;
        var position = 12;
        while (position + 8 <= wave.Length)
        {
            var id = Encoding.ASCII.GetString(wave, position, 4);
            var size = BitConverter.ToInt32(wave, position + 4);
            var body = position + 8;
            if (size < 0 || body + size > wave.Length) size = wave.Length - body;
            if (id == "fmt " && size >= 16)
            {
                format = BitConverter.ToInt16(wave, body); channels = BitConverter.ToInt16(wave, body + 2);
                rate = BitConverter.ToInt32(wave, body + 4); bits = BitConverter.ToInt16(wave, body + 14);
                if (format == -2 && size >= 40) format = BitConverter.ToInt16(wave, body + 24); // WAVE_FORMAT_EXTENSIBLE: the sub-format's first word
            }
            else if (id == "data")
            {
                if (format != 1 || bits != 16 || channels is not (1 or 2) || rate is not (>= 8000 and <= 192000)) return null;
                var samples = new short[size / 2];
                Buffer.BlockCopy(wave, body, samples, 0, samples.Length * 2);
                if (!BitConverter.IsLittleEndian) for (var i = 0; i < samples.Length; i++) samples[i] = (short)((ushort)samples[i] >> 8 | (ushort)samples[i] << 8);
                return new UiSoundClip(samples, channels.Value, rate.Value);
            }
            position = body + size + (size & 1);
        }
        return null;
    }

    private static UiSoundClip Scale(UiSoundClip clip, double volume)
    {
        if (volume >= 0.999) return clip;
        var scaled = new short[clip.Samples.Length];
        for (var i = 0; i < scaled.Length; i++) scaled[i] = (short)Math.Round(clip.Samples[i] * volume);
        return clip with { Samples = scaled };
    }

    /// <summary>
    /// The built-in sounds: short, soft and tonal, closer to a console menu than a desktop beep. Each note is a sine
    /// with a little second harmonic, a 3 ms attack (no click) and an exponential decay.
    /// </summary>
    public static UiSoundClip Synthesize(UiSound sound)
    {
        var notes = sound switch
        {
            UiSound.Move => new[] { (Start: 0.0, Hz: 1760.0, Length: 0.045, Level: 0.16, Decay: 70.0) },
            UiSound.Accept => new[] { (0.0, 880.0, 0.09, 0.30, 28.0), (0.055, 1318.5, 0.16, 0.26, 22.0) },
            UiSound.Back => new[] { (0.0, 987.8, 0.08, 0.24, 30.0), (0.05, 659.3, 0.14, 0.22, 24.0) },
            UiSound.Page => new[] { (0.0, 1174.7, 0.07, 0.18, 40.0), (0.035, 1568.0, 0.09, 0.14, 40.0) },
            UiSound.Launch => new[] { (0.0, 523.3, 0.30, 0.22, 9.0), (0.07, 659.3, 0.30, 0.22, 9.0), (0.14, 784.0, 0.34, 0.22, 8.0), (0.21, 1046.5, 0.55, 0.26, 6.0) },
            _ => new[] { (0.0, 233.1, 0.11, 0.30, 18.0), (0.13, 220.0, 0.16, 0.30, 16.0) },
        };
        var total = notes.Max(note => note.Item1 + note.Item3);
        var buffer = new double[(int)Math.Ceiling(total * SampleRate) + 1];
        foreach (var (start, hz, length, level, decay) in notes)
        {
            var first = (int)(start * SampleRate);
            var count = (int)(length * SampleRate);
            for (var i = 0; i < count && first + i < buffer.Length; i++)
            {
                var t = i / (double)SampleRate;
                var envelope = Math.Min(1, t / 0.003) * Math.Exp(-decay * t) * Math.Min(1, (length - t) / 0.006);
                var wave = Math.Sin(2 * Math.PI * hz * t) + 0.18 * Math.Sin(4 * Math.PI * hz * t);
                if (sound == UiSound.Error) wave += 0.25 * Math.Sin(6 * Math.PI * hz * t); // a little grit, so it reads as "no"
                buffer[first + i] += level * envelope * wave;
            }
        }
        var samples = new short[buffer.Length];
        for (var i = 0; i < samples.Length; i++) samples[i] = (short)Math.Round(Math.Clamp(buffer[i], -1, 1) * 32000);
        return new UiSoundClip(samples, 1, SampleRate);
    }
}

/// <summary>Plays a clip. Each shell has one; tests use a recording one.</summary>
public interface IUiSoundOutput : IDisposable
{
    void Play(UiSound sound, UiSoundClip clip);
}

/// <summary>
/// The player's launcher-wide choices that are not game settings (sounds on or off). Saved beside the window
/// placement in the player's data folder, so an update that replaces the exe keeps them.
/// </summary>
public sealed record LauncherPreferences
{
    public bool Sounds { get; init; } = true;
    /// <summary>The jukebox's mode by name (One, InOrder, Repeat, Shuffle) and its volume, 0 to 1 (0.13.0).</summary>
    public string JukeboxMode { get; init; } = "InOrder";
    public double JukeboxVolume { get; init; } = 0.8;

    /// <summary>The launcher's language the player chose, e.g. "pt-BR"; null follows the system (0.22.0).</summary>
    public string? Language { get; init; }

    public const string FileName = "launcher-preferences.json";

    public static LauncherPreferences Load(string folder)
    {
        try
        {
            var path = Path.Combine(folder, FileName);
            return File.Exists(path) ? JsonSerializer.Deserialize<LauncherPreferences>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return new(); }
    }

    /// <summary>Best effort: a read-only folder keeps the choice for this run only.</summary>
    public void Save(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, FileName);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// What the shells call: resolves and caches each moment's clip once, respects the player's on/off choice, and
/// hands it to the output. Never throws: a broken audio device must not break the launcher.
/// </summary>
public sealed class UiSoundPlayer : IDisposable
{
    private readonly IUiSoundOutput? output;
    private readonly UiSoundFiles? files;
    private readonly double volume;
    private readonly Dictionary<UiSound, UiSoundClip?> cache = new();

    public UiSoundPlayer(IUiSoundOutput? output, UiSoundFiles? files, double volume, bool enabled)
    {
        this.output = output; this.files = files; this.volume = volume; Enabled = enabled;
    }

    public bool Enabled { get; set; }
    /// <summary>True when there is somewhere to play to (the Sounds switch is hidden otherwise).</summary>
    public bool Available => output is not null;

    public void Play(UiSound sound)
    {
        if (!Enabled || output is null) return;
        try
        {
            if (!cache.TryGetValue(sound, out var clip)) cache[sound] = clip = UiSoundBank.Clip(sound, files, volume);
            if (clip is not null) output.Play(sound, clip);
        }
        catch (Exception) { /* audio is decoration; never let it take the launcher down */ }
    }

    public void Dispose() => output?.Dispose();
}
