namespace Companion.Launcher.Core;

/// <summary>One credited name, with what it is credited for when the group lists that ("Herringway" · "ebsrc").</summary>
public sealed record CreditEntry(string Name, string? Role = null);

/// <summary>A heading and the names under it, in the order the original credits give them.</summary>
public sealed record CreditGroup(string Title, IReadOnlyList<CreditEntry> Entries, string? Note = null)
{
    /// <summary>A group of plain names.</summary>
    public static CreditGroup Of(string title, params string[] names) => new(title, names.Select(name => new CreditEntry(name)).ToArray());
    /// <summary>A group of names that each say what they are credited for.</summary>
    public static CreditGroup WithRoles(string title, params (string Name, string Role)[] entries) =>
        new(title, entries.Select(entry => new CreditEntry(entry.Name, entry.Role)).ToArray());
}

/// <summary>A web page the player can open from the Credits page. Only https and http addresses are accepted.</summary>
public sealed record CreditLink(string Label, Uri Address);

/// <summary>What the Credits page shows: a paragraph, links, the groups, and a closing line.</summary>
public sealed record GameCredits(string Intro, IReadOnlyList<CreditLink> Links, IReadOnlyList<CreditGroup> Groups, string? Closing = null)
{
    /// <summary>Throws when a group or link could not be shown properly, so a mistake is found on the first start.</summary>
    public GameCredits Validated()
    {
        if (Groups.Count == 0 || Groups.Any(group => string.IsNullOrWhiteSpace(group.Title) || group.Entries.Count == 0 || group.Entries.Any(entry => string.IsNullOrWhiteSpace(entry.Name))))
            throw new ArgumentException("Every credits group needs a title and at least one name.");
        if (Links.Any(link => string.IsNullOrWhiteSpace(link.Label) || !link.Address.IsAbsoluteUri || link.Address.Scheme is not ("https" or "http")))
            throw new ArgumentException("A credits link needs a label and an https address.");
        return this;
    }
}

/// <summary>Optional (0.18.0): the people who made the game. Adapters that implement it get a Credits page; others see no change.</summary>
public interface IGameCredits
{
    GameCredits Credits { get; }
}
