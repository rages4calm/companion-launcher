using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Companion.Launcher.Core;

namespace Companion.Launcher.RetroAchievements;

/// <summary>A signed-in account. Only the token is ever stored; the password is used once and discarded.</summary>
public sealed record RaCredentials(string User, string Token);

public sealed record RaAccount(string User, string Token, int Score, int SoftcoreScore);

/// <summary>Which RetroAchievements game the profile plays: a known game ID, the player's ROM hash, or both.</summary>
public sealed record RaGameReference(string Title, int? GameId = null, string? Hash = null);

public sealed record RaAchievement(int Id, string Title, string Description, int Points, string BadgeName, bool Official, bool Unlocked, bool UnlockedHardcore);

public sealed record RaGameProgress(int GameId, string Title, IReadOnlyList<RaAchievement> Achievements)
{
    public IEnumerable<RaAchievement> Official => Achievements.Where(achievement => achievement.Official);
    public int Earned => Official.Count(achievement => achievement.Unlocked || achievement.UnlockedHardcore);
    public int PointsEarned => Official.Where(achievement => achievement.Unlocked || achievement.UnlockedHardcore).Sum(achievement => achievement.Points);
    public int PointsTotal => Official.Sum(achievement => achievement.Points);
}

public sealed class RetroAchievementsException : Exception
{
    public bool IsOffline { get; }
    public bool IsCredentialError { get; }
    public RetroAchievementsException(string message, bool offline = false, bool credentials = false, Exception? inner = null) : base(message, inner)
    { IsOffline = offline; IsCredentialError = credentials; }
}

/// <summary>How the game hands the account to its rcheevos runtime.</summary>
public interface IRaCredentialStore
{
    RaCredentials? Load();
    void Save(RaCredentials credentials);
    void Clear();
    /// <summary>Shown to the player, e.g. the token file's location.</summary>
    string Description { get; }
}

/// <summary>
/// The snesrecomp format: <c>retroachievements.token</c> holding the user name, a newline and the token.
/// Written atomically; on Unix the file is created owner-read/write only.
/// </summary>
public sealed class TokenFileStore : IRaCredentialStore
{
    public string FilePath { get; }
    public TokenFileStore(string path) => FilePath = Path.GetFullPath(path);
    public string Description => FilePath;

    public RaCredentials? Load()
    {
        if (!File.Exists(FilePath)) return null;
        var info = new FileInfo(FilePath);
        if (info.Length > 4096) throw new InvalidDataException(Tr("The RetroAchievements token file is not valid."));
        var lines = File.ReadAllLines(FilePath).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        if (lines.Length < 2 || !RetroAchievementsClient.IsSafeField(lines[0]) || !RetroAchievementsClient.IsSafeField(lines[1])) return null;
        return new(lines[0], lines[1]);
    }

    public void Save(RaCredentials credentials)
    {
        if (!RetroAchievementsClient.IsSafeField(credentials.User) || !RetroAchievementsClient.IsSafeField(credentials.Token))
            throw new ArgumentException(Tr("The account details contain characters that cannot be stored."));
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(credentials.User + "\n" + credentials.Token + "\n"));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void Clear() { if (File.Exists(FilePath)) File.Delete(FilePath); }
}

/// <summary>
/// The few RetroAchievements server calls a launcher needs, made the same way rcheevos makes them
/// (form POSTs to <c>dorequest.php</c>, so no secret ever appears in a URL).
/// </summary>
public sealed class RetroAchievementsClient : IDisposable
{
    public static readonly Uri DefaultEndpoint = new("https://retroachievements.org/dorequest.php");
    public static readonly Uri SignUpPage = new("https://retroachievements.org/");
    private readonly HttpClient http;
    private readonly Uri endpoint;

    /// <param name="clientName">Product token for the User-Agent, e.g. <c>IllusionOfGaiaCompanion</c>.</param>
    public RetroAchievementsClient(string clientName, string? clientVersion = null, HttpMessageHandler? handler = null, Uri? endpoint = null)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(clientName, "^[A-Za-z0-9._-]{1,64}$")) throw new ArgumentException("Use a simple product name for the RetroAchievements client.", nameof(clientName));
        this.endpoint = endpoint ?? DefaultEndpoint;
        if (this.endpoint.Scheme != Uri.UriSchemeHttps && !this.endpoint.IsLoopback) throw new ArgumentException("RetroAchievements requests must use HTTPS.", nameof(endpoint));
        http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(20);
        var version = clientVersion ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0";
        var kit = typeof(RetroAchievementsClient).Assembly.GetName().Version?.ToString(3) ?? "0";
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{clientName}/{version}");
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"({RuntimeInformation.OSDescription.Replace('(', ' ').Replace(')', ' ').Trim()})");
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"CompanionLauncher/{kit}");
    }

    public async Task<RaAccount> LoginAsync(string user, string password, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(password)) throw new RetroAchievementsException(Tr("Enter your RetroAchievements user name and password."), credentials: true);
        return ParseLogin(await PostAsync(new() { ["r"] = "login2", ["u"] = user.Trim(), ["p"] = password }, cancel));
    }

    /// <summary>Confirms a stored token still works (the server answers like a password login).</summary>
    public async Task<RaAccount> VerifyTokenAsync(RaCredentials credentials, CancellationToken cancel = default) =>
        ParseLogin(await PostAsync(new() { ["r"] = "login2", ["u"] = credentials.User, ["t"] = credentials.Token }, cancel));

    public async Task<int> ResolveHashAsync(string hash, CancellationToken cancel = default)
    {
        using var document = await PostAsync(new() { ["r"] = "gameid", ["m"] = hash.ToLowerInvariant() }, cancel);
        return document.RootElement.TryGetProperty("GameID", out var id) && id.TryGetInt32(out var value) ? value : 0;
    }

    public async Task<RaGameProgress> FetchProgressAsync(RaCredentials credentials, int gameId, CancellationToken cancel = default)
    {
        if (gameId <= 0) throw new ArgumentOutOfRangeException(nameof(gameId));
        using var patch = await PostAsync(new() { ["r"] = "patch", ["u"] = credentials.User, ["t"] = credentials.Token, ["g"] = gameId.ToString() }, cancel);
        var softcore = await UnlocksAsync(credentials, gameId, hardcore: false, cancel);
        var hardcore = await UnlocksAsync(credentials, gameId, hardcore: true, cancel);
        var data = patch.RootElement.GetProperty("PatchData");
        var list = new List<RaAchievement>();
        if (data.TryGetProperty("Achievements", out var achievements) && achievements.ValueKind == JsonValueKind.Array)
            foreach (var item in achievements.EnumerateArray())
            {
                var id = item.GetProperty("ID").GetInt32();
                list.Add(new(id, String(item, "Title"), String(item, "Description"), Int(item, "Points"), String(item, "BadgeName"),
                    Int(item, "Flags") == 3, softcore.Contains(id), hardcore.Contains(id)));
            }
        return new(gameId, String(data, "Title"), list);
    }

    private async Task<HashSet<int>> UnlocksAsync(RaCredentials credentials, int gameId, bool hardcore, CancellationToken cancel)
    {
        using var document = await PostAsync(new() { ["r"] = "unlocks", ["u"] = credentials.User, ["t"] = credentials.Token, ["g"] = gameId.ToString(), ["h"] = hardcore ? "1" : "0" }, cancel);
        var set = new HashSet<int>();
        if (document.RootElement.TryGetProperty("UserUnlocks", out var unlocks) && unlocks.ValueKind == JsonValueKind.Array)
            foreach (var value in unlocks.EnumerateArray()) if (value.TryGetInt32(out var id)) set.Add(id);
        return set;
    }

    private async Task<JsonDocument> PostAsync(Dictionary<string, string> form, CancellationToken cancel)
    {
        HttpResponseMessage response;
        try { response = await http.PostAsync(endpoint, new FormUrlEncodedContent(form), cancel); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { throw new RetroAchievementsException(Tr("RetroAchievements could not be reached. Check your connection and try again."), offline: true, inner: error); }
        using (response)
        {
            var body = await response.Content.ReadAsByteArrayAsync(cancel);
            if (body.Length > 8 * 1024 * 1024) throw new RetroAchievementsException(Tr("RetroAchievements sent an unexpectedly large reply."));
            JsonDocument document;
            try { document = JsonDocument.Parse(body); }
            catch (JsonException error)
            {
                throw new RetroAchievementsException(response.IsSuccessStatusCode ? Tr("RetroAchievements sent a reply this launcher does not understand.")
                    : TrF($"RetroAchievements answered with HTTP {(int)response.StatusCode}."), offline: (int)response.StatusCode >= 500, inner: error);
            }
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("Success", out var success) || success.ValueKind != JsonValueKind.True)
            {
                var message = document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("Error", out var error) && error.ValueKind == JsonValueKind.String
                    ? error.GetString()! : TrF($"RetroAchievements refused the request (HTTP {(int)response.StatusCode}).");
                var credentials = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
                    (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("Code", out var code) && code.GetString() is "invalid_credentials" or "expired_token" or "access_denied");
                document.Dispose();
                throw new RetroAchievementsException(message, credentials: credentials);
            }
            return document;
        }
    }

    private static RaAccount ParseLogin(JsonDocument document)
    {
        using (document)
        {
            var root = document.RootElement;
            var user = String(root, "User");
            var token = String(root, "Token");
            if (!IsSafeField(user) || !IsSafeField(token)) throw new RetroAchievementsException(Tr("RetroAchievements did not return a usable sign-in token."));
            return new(user, token, Int(root, "Score"), Int(root, "SoftcoreScore"));
        }
    }

    internal static bool IsSafeField(string value) => value.Length is > 0 and <= 512 && value.All(character => character > ' ' && character != '=' && character < 127);
    private static string String(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static int Int(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;

    public void Dispose() => http.Dispose();
}

/// <summary>
/// Opt-in for adapters whose runtime embeds rcheevos. The launcher signs in, hands the token to the runtime through
/// <see cref="CredentialStore"/>, shows the set and the player's unlocks, and never awards anything itself.
/// </summary>
public interface IRetroAchievementsGame
{
    /// <summary>User-Agent product token, e.g. <c>IllusionOfGaiaCompanion</c>.</summary>
    string RaClientName { get; }
    IRaCredentialStore CredentialStore(ProfileDescriptor profile);
    /// <summary>A Boolean option the runtime reads to turn RetroAchievements on (it flows through Apply like any option).</summary>
    string? EnabledOptionId => "retroachievements.enabled";
    /// <summary>Null when this profile's content has no RetroAchievements set (a randomizer seed, a translation, a mod pack…).</summary>
    RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values);
    /// <summary>Why unlocks are paused for this configuration (cheats on, modified content…), or null.</summary>
    string? BlockedReason(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => null;
    /// <summary>True only when the runtime genuinely enforces Hardcore rules. Default: Casual (softcore) only.</summary>
    bool HardcoreSupported => false;
    /// <summary>A Boolean option for Hardcore, read only when <see cref="HardcoreSupported"/> is true.</summary>
    string? HardcoreOptionId => null;
    HttpMessageHandler? RaHttpHandler => null;
    Uri? RaEndpoint => null;
}

/// <summary>Launcher-side RetroAchievements state for one adapter. UI shells drive it; it has no UI dependency.</summary>
public sealed class RetroAchievementsService : IDisposable
{
    private readonly IRetroAchievementsGame game;
    private readonly RetroAchievementsClient client;
    public RetroAchievementsService(IRetroAchievementsGame game)
    {
        this.game = game;
        client = new RetroAchievementsClient(game.RaClientName, handler: game.RaHttpHandler, endpoint: game.RaEndpoint);
    }

    public IRetroAchievementsGame Game => game;
    public RaGameProgress? LastProgress { get; private set; }
    public string? LastError { get; private set; }

    public RaCredentials? Account(ProfileDescriptor profile)
    {
        try { return game.CredentialStore(profile).Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { LastError = error.Message; return null; }
    }

    /// <summary>Signs in with a password the caller must not retain, and stores only the returned token.</summary>
    public async Task<RaAccount> SignInAsync(ProfileDescriptor profile, string user, string password, CancellationToken cancel = default)
    {
        var account = await client.LoginAsync(user, password, cancel);
        game.CredentialStore(profile).Save(new(account.User, account.Token));
        LastError = null;
        return account;
    }

    public void SignOut(ProfileDescriptor profile)
    {
        game.CredentialStore(profile).Clear();
        LastProgress = null;
    }

    public async Task<RaGameProgress?> RefreshAsync(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, CancellationToken cancel = default)
    {
        LastError = null;
        var account = Account(profile) ?? throw new RetroAchievementsException(Tr("Sign in to see your progress."), credentials: true);
        var reference = game.GameFor(profile, values);
        if (reference is null) { LastProgress = null; return null; }
        var id = reference.GameId ?? 0;
        if (id <= 0 && reference.Hash is { Length: > 0 } hash) id = await client.ResolveHashAsync(hash, cancel);
        if (id <= 0) throw new RetroAchievementsException(TrF($"RetroAchievements does not recognise this copy of {reference.Title}. Use the supported, unmodified ROM."));
        try { LastProgress = await client.FetchProgressAsync(account, id, cancel); }
        catch (RetroAchievementsException error) { LastError = error.Message; throw; }
        return LastProgress;
    }

    public bool IsEnabled(IReadOnlyDictionary<string, JsonElement> values) =>
        game.EnabledOptionId is { } id && values.TryGetValue(id, out var value) && value.ValueKind == JsonValueKind.True;

    public bool IsHardcore(IReadOnlyDictionary<string, JsonElement> values) =>
        game.HardcoreSupported && game.HardcoreOptionId is { } id && values.TryGetValue(id, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>One plain sentence about what the next session will do.</summary>
    public string SessionSummary(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values)
    {
        if (!IsEnabled(values)) return Tr("RetroAchievements is off for this game.");
        if (game.GameFor(profile, values) is null) return Tr("This profile's content has no RetroAchievements set, so unlocks stay off.");
        if (game.BlockedReason(profile, values) is { } reason) return reason;
        if (Account(profile) is null) return Tr("RetroAchievements is on, but you are not signed in. The game will run without it.");
        return IsHardcore(values) ? Tr("Hardcore: unlocks count toward Hardcore points; save states and cheats are refused by the game.")
            : Tr("Casual mode: unlocks count as softcore.");
    }

    public void Dispose() => client.Dispose();
}
