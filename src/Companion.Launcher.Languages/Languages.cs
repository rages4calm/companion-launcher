using Companion.Launcher.Core;

namespace Companion.Launcher.Languages;

/// <summary>A language as the player sees it on the Language page.</summary>
/// <param name="Code">The value of the game's language option for this language.</param>
/// <param name="Ready">The game can play in it now (built in, or its translation is in place).</param>
/// <param name="Detail">One sentence: where it comes from, or what is still needed.</param>
/// <param name="KeepsAchievements">False when choosing it turns RetroAchievements off for the session.</param>
public sealed record LanguageInfo(string Code, string Name, bool Ready, string Detail = "", string Credit = "", bool KeepsAchievements = true);

/// <summary>What a translation patch turned out to be.</summary>
public sealed record LanguagePatchMatch(string Code, string Name);

/// <summary>A game with more than one language. Declare the language as a Choice option in a section named "Language"
/// (it moves to the Language page and is applied with the other settings); the page adds which languages are ready
/// and, when <see cref="PatchDirectory"/> is not null, a way to add a translation patch the player owns.</summary>
public interface ILanguageGame
{
    /// <summary>The Choice option that holds the language.</summary>
    string LanguageOptionId { get; }
    /// <summary>Every language the game knows, in the order to show them.</summary>
    IReadOnlyList<LanguageInfo> Languages(ProfileDescriptor profile);
    /// <summary>Where translation patches go, or null when the game takes none.</summary>
    string? PatchDirectory(ProfileDescriptor profile) => null;
    /// <summary>Which language <paramref name="path"/> provides. Throw InvalidDataException with a plain reason when the
    /// game does not recognise it (a different version, a different game, a ROM instead of a patch).</summary>
    LanguagePatchMatch IdentifyPatch(ProfileDescriptor profile, string path) =>
        throw new InvalidDataException(Tr("This game does not take translation patches."));
}

/// <summary>Adds translation patches to the game's patch folder.</summary>
public static class LanguagePatches
{
    /// <summary>Largest patch accepted; translation patches are far smaller.</summary>
    public const long MaximumBytes = 32L * 1024 * 1024;

    /// <summary>Checks <paramref name="path"/> with the game, then copies it into the patch folder under its own name. A file
    /// already there with the same name is replaced only by a copy the game also recognised. Nothing is applied here:
    /// the game reads the patch when it starts.</summary>
    public static LanguagePatchMatch Add(ILanguageGame game, ProfileDescriptor profile, string path)
    {
        var directory = game.PatchDirectory(profile) ?? throw new InvalidOperationException(Tr("This game does not take translation patches."));
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException(Tr("That file does not exist."), full);
        var length = new FileInfo(full).Length;
        if (length == 0 || length > MaximumBytes) throw new InvalidDataException(Tr("That is not a translation patch (its size is wrong)."));
        Span<byte> head = stackalloc byte[8];
        using (var stream = File.OpenRead(full)) head = head[..stream.Read(head)];
        if (RomIdentity.ArchiveKind(head) is { } archive)
            throw new InvalidDataException(TrF($"This is a {archive} archive. Extract it and choose the patch file inside."));
        var match = game.IdentifyPatch(profile, full);
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(Path.GetFullPath(directory), Path.GetFileName(full));
        if (string.Equals(destination, full, StringComparison.OrdinalIgnoreCase)) return match;
        var temporary = destination + ".adding-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.Copy(full, temporary);
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return match;
    }
}
