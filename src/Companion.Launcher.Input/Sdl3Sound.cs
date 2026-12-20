using System.Runtime.InteropServices;
using Companion.Launcher.Core;

namespace Companion.Launcher.Input;

/// <summary>Finds the SDL3 library the same way for controllers and sound: the game's folders first, then the launcher's, then the system.</summary>
internal static class Sdl3Library
{
    public static IntPtr Load(IEnumerable<string>? searchDirectories)
    {
        var names = OperatingSystem.IsWindows() ? new[] { "SDL3.dll" } : OperatingSystem.IsMacOS() ? new[] { "libSDL3.0.dylib", "libSDL3.dylib" } : new[] { "libSDL3.so.0", "libSDL3.so" };
        var library = IntPtr.Zero;
        foreach (var directory in (searchDirectories ?? Array.Empty<string>()).Append(AppContext.BaseDirectory))
            foreach (var name in names)
                if (library == IntPtr.Zero && File.Exists(Path.Combine(directory, name))) NativeLibrary.TryLoad(Path.Combine(directory, name), out library);
        foreach (var name in names) if (library == IntPtr.Zero) NativeLibrary.TryLoad(name, out library);
        return library;
    }
}

/// <summary>
/// Interface sounds through SDL3's audio (the cross-platform shell has no sound API of its own). Opens one 16-bit
/// stream on the default playback device lazily, on the first sound, and replaces whatever is still playing, the way
/// a menu does. Unavailable (and silent) when SDL3 is missing or no device opens.
/// </summary>
public sealed unsafe class Sdl3UiSoundOutput : IUiSoundOutput
{
    private const uint InitAudio = 0x00000010;
    private const uint DefaultPlayback = 0xFFFFFFFF;
    private const int S16LE = 0x8010;

    [StructLayout(LayoutKind.Sequential)] private struct AudioSpec { public int Format; public int Channels; public int Freq; }

    private readonly IntPtr library;
    private delegate* unmanaged[Cdecl]<uint, byte> init;
    private delegate* unmanaged[Cdecl]<uint, void> quit;
    private delegate* unmanaged[Cdecl]<uint, AudioSpec*, IntPtr, IntPtr, IntPtr> openStream;
    private delegate* unmanaged[Cdecl]<IntPtr, void*, int, byte> put;
    private delegate* unmanaged[Cdecl]<IntPtr, byte> clear, resume;
    private delegate* unmanaged[Cdecl]<IntPtr, void> destroy;
    private bool initialized, failed;
    private IntPtr stream;
    private AudioSpec current;

    public bool Available => library != IntPtr.Zero && !failed;

    public Sdl3UiSoundOutput(IEnumerable<string>? searchDirectories = null)
    {
        library = Sdl3Library.Load(searchDirectories);
        if (library == IntPtr.Zero) return;
        try
        {
            IntPtr F(string name) => NativeLibrary.GetExport(library, name);
            init = (delegate* unmanaged[Cdecl]<uint, byte>)F("SDL_InitSubSystem");
            quit = (delegate* unmanaged[Cdecl]<uint, void>)F("SDL_QuitSubSystem");
            openStream = (delegate* unmanaged[Cdecl]<uint, AudioSpec*, IntPtr, IntPtr, IntPtr>)F("SDL_OpenAudioDeviceStream");
            put = (delegate* unmanaged[Cdecl]<IntPtr, void*, int, byte>)F("SDL_PutAudioStreamData");
            clear = (delegate* unmanaged[Cdecl]<IntPtr, byte>)F("SDL_ClearAudioStream");
            resume = (delegate* unmanaged[Cdecl]<IntPtr, byte>)F("SDL_ResumeAudioStreamDevice");
            destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("SDL_DestroyAudioStream");
        }
        catch (EntryPointNotFoundException) { failed = true; }
    }

    public void Play(UiSound sound, UiSoundClip clip)
    {
        if (!Available) return;
        if (!initialized)
        {
            if (init(InitAudio) == 0) { failed = true; return; }
            initialized = true;
        }
        var spec = new AudioSpec { Format = S16LE, Channels = clip.Channels, Freq = clip.SampleRate };
        if (stream == IntPtr.Zero || spec.Channels != current.Channels || spec.Freq != current.Freq)
        {
            if (stream != IntPtr.Zero) destroy(stream);
            stream = openStream(DefaultPlayback, &spec, IntPtr.Zero, IntPtr.Zero);
            if (stream == IntPtr.Zero) { failed = true; return; }
            current = spec;
            resume(stream);
        }
        var bytes = clip.ToPcmBytes();
        clear(stream);
        fixed (byte* data = bytes) put(stream, data, bytes.Length);
    }

    public void Dispose()
    {
        if (stream != IntPtr.Zero) { destroy(stream); stream = IntPtr.Zero; }
        if (initialized) { quit(InitAudio); initialized = false; }
    }
}

/// <summary>
/// Streamed music through SDL3's audio (0.13.0), for the jukebox: a second stream on the default playback device, fed as
/// PCM arrives (<see cref="IPcmStreamOutput"/>), separate from <see cref="Sdl3UiSoundOutput"/> so an interface sound
/// never cuts the music. SDL converts the game's rate (32 kHz for SNES music) to the device's. Unavailable when SDL3 is
/// missing or no device opens.
/// </summary>
public sealed unsafe class Sdl3PcmStreamOutput : IPcmStreamOutput
{
    private const uint InitAudio = 0x00000010;
    private const uint DefaultPlayback = 0xFFFFFFFF;
    private const int S16LE = 0x8010;

    [StructLayout(LayoutKind.Sequential)] private struct AudioSpec { public int Format; public int Channels; public int Freq; }

    private readonly IntPtr library;
    private readonly object gate = new();
    private delegate* unmanaged[Cdecl]<uint, byte> init;
    private delegate* unmanaged[Cdecl]<uint, void> quit;
    private delegate* unmanaged[Cdecl]<uint, AudioSpec*, IntPtr, IntPtr, IntPtr> openStream;
    private delegate* unmanaged[Cdecl]<IntPtr, void*, int, byte> put;
    private delegate* unmanaged[Cdecl]<IntPtr, int> queued;
    private delegate* unmanaged[Cdecl]<IntPtr, byte> clear, resume;
    private delegate* unmanaged[Cdecl]<IntPtr, void> destroy;
    private bool initialized, failed;
    private IntPtr stream;
    private AudioSpec current;

    public bool Available => library != IntPtr.Zero && !failed;

    public Sdl3PcmStreamOutput(IEnumerable<string>? searchDirectories = null)
    {
        library = Sdl3Library.Load(searchDirectories);
        if (library == IntPtr.Zero) return;
        try
        {
            IntPtr F(string name) => NativeLibrary.GetExport(library, name);
            init = (delegate* unmanaged[Cdecl]<uint, byte>)F("SDL_InitSubSystem");
            quit = (delegate* unmanaged[Cdecl]<uint, void>)F("SDL_QuitSubSystem");
            openStream = (delegate* unmanaged[Cdecl]<uint, AudioSpec*, IntPtr, IntPtr, IntPtr>)F("SDL_OpenAudioDeviceStream");
            put = (delegate* unmanaged[Cdecl]<IntPtr, void*, int, byte>)F("SDL_PutAudioStreamData");
            queued = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetAudioStreamQueued");
            clear = (delegate* unmanaged[Cdecl]<IntPtr, byte>)F("SDL_ClearAudioStream");
            resume = (delegate* unmanaged[Cdecl]<IntPtr, byte>)F("SDL_ResumeAudioStreamDevice");
            destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("SDL_DestroyAudioStream");
        }
        catch (EntryPointNotFoundException) { failed = true; }
    }

    public bool Open(int sampleRate, int channels)
    {
        lock (gate)
        {
            if (!Available) return false;
            if (!initialized)
            {
                if (init(InitAudio) == 0) { failed = true; return false; }
                initialized = true;
            }
            var spec = new AudioSpec { Format = S16LE, Channels = channels, Freq = sampleRate };
            if (stream != IntPtr.Zero && spec.Channels == current.Channels && spec.Freq == current.Freq) return true;
            if (stream != IntPtr.Zero) destroy(stream);
            stream = openStream(DefaultPlayback, &spec, IntPtr.Zero, IntPtr.Zero);
            if (stream == IntPtr.Zero) return false;
            current = spec;
            resume(stream);
            return true;
        }
    }

    public int QueuedBytes
    {
        get { lock (gate) return stream == IntPtr.Zero ? 0 : Math.Max(0, queued(stream)); }
    }

    public void Put(ReadOnlySpan<byte> pcm)
    {
        lock (gate)
        {
            if (stream == IntPtr.Zero || pcm.IsEmpty) return;
            fixed (byte* data = pcm) put(stream, data, pcm.Length);
        }
    }

    public void Clear()
    {
        lock (gate) { if (stream != IntPtr.Zero) clear(stream); }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (stream != IntPtr.Zero) { destroy(stream); stream = IntPtr.Zero; }
            if (initialized) { quit(InitAudio); initialized = false; }
        }
    }
}
