namespace Companion.Launcher.Core;

/// <summary>
/// A sound device that is fed 16-bit little-endian PCM as it arrives (0.13.0), for music that streams, such as the
/// jukebox. Separate from <see cref="IUiSoundOutput"/>: interface sounds use their own stream, so a click never cuts the
/// music. Calls come from one feeding thread.
/// </summary>
public interface IPcmStreamOutput : IDisposable
{
    /// <summary>Opens (or reopens) the device for this format. False when no sound device can play.</summary>
    bool Open(int sampleRate, int channels);
    /// <summary>Bytes handed over and not yet heard. The feeder keeps this near a small target (about 150 ms).</summary>
    int QueuedBytes { get; }
    /// <summary>Queues PCM to be heard after what is already queued.</summary>
    void Put(ReadOnlySpan<byte> pcm);
    /// <summary>Drops everything queued, at once (stop, or a new track).</summary>
    void Clear();
}
