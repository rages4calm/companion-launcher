using global::Android.Media;
using Companion.Launcher.Core;

namespace Companion.Launcher.Android;

/// <summary>
/// Interface sounds on Android (0.14.0): one low-latency <see cref="AudioTrack"/> per format, kept open. A new sound
/// replaces the one playing, the way a menu does (pause and flush, then write). Writing happens on a worker thread, so
/// the UI never waits on audio. Pass it to the Companion view (<c>CompanionApp.SoundOutputFactory</c>).
/// </summary>
public sealed class AndroidUiSoundOutput : IUiSoundOutput
{
    readonly object gate = new();
    readonly AutoResetEvent wake = new(false);
    readonly Thread worker;
    AudioTrack? track;
    (int Rate, int Channels) format;
    short[]? pending;
    int generation;
    volatile bool disposed;

    public AndroidUiSoundOutput()
    {
        worker = new Thread(Run) { IsBackground = true, Name = "Companion UI sounds" };
        worker.Start();
    }

    public void Play(UiSound sound, UiSoundClip clip)
    {
        if (disposed || clip.Samples.Length == 0) return;
        lock (gate)
        {
            if (track is null || format != (clip.SampleRate, clip.Channels))
            {
                Release();
                track = Create(clip.SampleRate, clip.Channels);
                format = (clip.SampleRate, clip.Channels);
                if (track is null) return;
            }
            try { track.Pause(); track.Flush(); track.Play(); }   // cut the sound still playing; Pause also ends a blocked write
            catch (Java.Lang.IllegalStateException) { Release(); return; }
            pending = clip.Samples;
            generation++;
        }
        wake.Set();
    }

    void Run()
    {
        while (!disposed)
        {
            wake.WaitOne();
            short[]? samples;
            AudioTrack? target;
            int ticket;
            lock (gate) { samples = pending; pending = null; target = track; ticket = generation; }
            if (samples is null || target is null) continue;
            var offset = 0;
            while (offset < samples.Length && !disposed)
            {
                int written;
                try { written = target.Write(samples, offset, samples.Length - offset, WriteMode.Blocking); }
                catch (Java.Lang.Exception) { break; }
                lock (gate) if (ticket != generation || target != track) break;   // a newer sound took over
                if (written <= 0) break;
                offset += written;
            }
        }
    }

    static AudioTrack? Create(int rate, int channels)
    {
        try
        {
            var mask = channels == 1 ? ChannelOut.Mono : ChannelOut.Stereo;
            var minimum = AudioTrack.GetMinBufferSize(rate, mask, Encoding.Pcm16bit);
            var built = new AudioTrack.Builder()
                .SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.AssistanceSonification)!.SetContentType(AudioContentType.Sonification)!.Build()!)!
                .SetAudioFormat(new AudioFormat.Builder().SetSampleRate(rate)!.SetChannelMask(mask)!.SetEncoding(Encoding.Pcm16bit)!.Build()!)!
                .SetTransferMode(AudioTrackMode.Stream)!
                .SetPerformanceMode(AudioTrackPerformanceMode.LowLatency)!
                .SetBufferSizeInBytes(Math.Max(minimum, rate * channels * 2 / 10))!
                .Build();
            return built.State == AudioTrackState.Initialized ? built : null;
        }
        catch (Java.Lang.Exception) { return null; }
    }

    void Release()
    {
        try { track?.Pause(); track?.Flush(); track?.Release(); } catch (Java.Lang.Exception) { }
        track?.Dispose();
        track = null;
        generation++;
    }

    public void Dispose()
    {
        disposed = true;
        lock (gate) Release();
        wake.Set();
    }
}
