using System.Text.RegularExpressions;

namespace Companion.Launcher.Updates;

/// <summary>
/// A version ordered by Semantic Versioning 2.0 precedence: numeric pre-release identifiers compare
/// numerically (beta.11 is newer than beta.9), a release outranks its own pre-releases, and build
/// metadata (+abc) is ignored for ordering. A leading "v" (as in a Git tag) is accepted.
/// </summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    private static readonly Regex Pattern = new(
        @"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.CultureInvariant);

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public IReadOnlyList<string> Prerelease { get; }
    public string Build { get; }
    public bool IsPrerelease => Prerelease.Count > 0;

    private SemanticVersion(int major, int minor, int patch, string[] prerelease, string build)
    {
        Major = major; Minor = minor; Patch = patch; Prerelease = prerelease; Build = build;
    }

    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = null!;
        if (text is null || text.Length > 256) return false;
        var match = Pattern.Match(text.Trim());
        if (!match.Success
            || !int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(match.Groups[3].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var patch))
            return false;
        var prerelease = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : Array.Empty<string>();
        // SemVer forbids leading zeros in numeric pre-release identifiers ("01").
        if (prerelease.Any(id => id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit))) return false;
        version = new SemanticVersion(major, minor, patch, prerelease, match.Groups[5].Success ? match.Groups[5].Value : "");
        return true;
    }

    public static SemanticVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException("Not a semantic version: " + text);

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null) return 1;
        var core = Major != other.Major ? Major.CompareTo(other.Major)
            : Minor != other.Minor ? Minor.CompareTo(other.Minor)
            : Patch.CompareTo(other.Patch);
        if (core != 0) return Math.Sign(core);
        if (Prerelease.Count == 0 || other.Prerelease.Count == 0)
            return Prerelease.Count == other.Prerelease.Count ? 0 : Prerelease.Count == 0 ? 1 : -1;
        for (var index = 0; index < Math.Min(Prerelease.Count, other.Prerelease.Count); index++)
        {
            string left = Prerelease[index], right = other.Prerelease[index];
            bool leftNumeric = left.All(char.IsAsciiDigit), rightNumeric = right.All(char.IsAsciiDigit);
            var step = leftNumeric && rightNumeric
                ? left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right)
                : leftNumeric ? -1 : rightNumeric ? 1 : string.CompareOrdinal(left, right);
            if (step != 0) return Math.Sign(step);
        }
        return Prerelease.Count.CompareTo(other.Prerelease.Count);
    }

    public bool Equals(SemanticVersion? other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is SemanticVersion version && Equals(version);
    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);

    /// <summary>Normalised form without "v" or build metadata, e.g. 1.4.0-beta.2. This fills {version} in asset patterns.</summary>
    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (Prerelease.Count == 0 ? "" : "-" + string.Join('.', Prerelease));

    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
}
