using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Launcher.Updates;

/// <summary>
/// Reads the release list and downloads verified packages. Production traffic is HTTPS to GitHub only
/// (api.github.com, github.com and *.githubusercontent.com, checked again after redirects). Sends no
/// identifiers beyond a fixed User-Agent; there is no telemetry.
/// </summary>
public sealed class UpdateClient : IDisposable
{
    private const long MaxFeedBytes = 8L << 20;
    private const long MaxChecksumBytes = 64L << 10;
    private readonly UpdateSource source;
    private readonly HttpClient http;

    /// <param name="source">The game's release source.</param>
    /// <param name="handler">Optional transport (tests supply a fake one; nothing reaches the network).</param>
    public UpdateClient(UpdateSource source, HttpMessageHandler? handler = null)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        handler ??= new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5, UseCookies = false };
        http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CompanionLauncher-Updater", "1"));
    }

    /// <summary>Only HTTPS from GitHub; with a test feed override, also other HTTPS hosts, loopback HTTP and file: URLs.</summary>
    public void RequireAllowed(Uri url)
    {
        var testing = source.FeedOverride is not null;
        if (url.Scheme == Uri.UriSchemeHttps)
        {
            if (testing) return;
            var host = url.Host.ToLowerInvariant();
            if (url.IsDefaultPort && (host is "api.github.com" or "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal))) return;
        }
        if (testing && (url.IsFile || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))) return;
        throw new UpdateException(TrF($"Refused to download from {url.Scheme}://{url.Host}: updates only come over HTTPS from GitHub."));
    }

    /// <summary>
    /// The newest offered release for <paramref name="platform"/> plus how many releases are published at all. A repository
    /// without a release list (GitHub answers 404 until the first release, or for a private repository) counts as none.
    /// </summary>
    public async Task<(UpdateRelease? Release, int Published)> FetchAsync(string platform, CancellationToken cancel = default)
    {
        var url = source.FeedUri;
        RequireAllowed(url);
        byte[] bytes;
        try { bytes = await ReadSmallAsync(url, MaxFeedBytes, TimeSpan.FromSeconds(20), "application/vnd.github+json", cancel).ConfigureAwait(false); }
        catch (UpdateException error) when (error.StatusCode == HttpStatusCode.NotFound) { return (null, 0); }
        var release = UpdateFeed.PickLatest(Encoding.UTF8.GetString(bytes), source, platform, out var published);
        return (release, published);
    }

    /// <summary>The newest offered release for <paramref name="platform"/>, or null when none carries its package.</summary>
    public async Task<UpdateRelease?> FetchLatestAsync(string platform, CancellationToken cancel = default)
    {
        var url = source.FeedUri;
        RequireAllowed(url);
        var bytes = await ReadSmallAsync(url, MaxFeedBytes, TimeSpan.FromSeconds(20), "application/vnd.github+json", cancel).ConfigureAwait(false);
        return UpdateFeed.PickLatest(Encoding.UTF8.GetString(bytes), source, platform);
    }

    /// <summary>
    /// Downloads the package to <paramref name="destination"/> and refuses it unless it matches the published
    /// SHA-256 (asset digest and/or .sha256 sidecar; both must agree when both exist). A release that publishes
    /// neither is refused before anything is downloaded. Returns the verified hash.
    /// </summary>
    public async Task<string> DownloadVerifiedAsync(UpdateRelease release, string destination, IProgress<UpdateProgress>? progress = null, CancellationToken cancel = default)
    {
        string? published = null;
        if (release.ChecksumFile is not null)
        {
            RequireAllowed(release.ChecksumFile.Url);
            var text = await ReadSmallAsync(release.ChecksumFile.Url, MaxChecksumBytes, TimeSpan.FromSeconds(30), "application/octet-stream", cancel).ConfigureAwait(false);
            published = UpdateFeed.ParseChecksumFile(Encoding.UTF8.GetString(text), release.Package.Name);
        }
        var digest = release.Package.Sha256;
        if (digest is null && published is null)
            throw new UpdateException(Tr("This release has no published SHA-256 checksum, so the download cannot be verified. Nothing was downloaded or installed."));
        if (digest is not null && published is not null && !string.Equals(digest, published, StringComparison.Ordinal))
            throw new UpdateException(Tr("The release's two published checksums disagree. Nothing was installed; please report this to the developer."));
        var expected = digest ?? published!;
        if (release.Package.Size > source.MaxDownloadBytes) throw new UpdateException(Tr("The download is larger than this launcher accepts. It was refused."));

        RequireAllowed(release.Package.Url);
        var partial = destination + ".partial";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            string actual;
            try
            {
                await using var input = await OpenAsync(release.Package.Url, "application/octet-stream", timeout.Token, cancel, out var lengthTask).ConfigureAwait(false);
                var total = lengthTask ?? release.Package.Size;
                if (total > source.MaxDownloadBytes) throw new UpdateException(Tr("The download is larger than this launcher accepts. It was refused."));
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                    {
                        done += read;
                        if (done > source.MaxDownloadBytes) throw new UpdateException(Tr("The download is larger than this launcher accepts. It was refused."));
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                        progress?.Report(new(/*tr*/ "Downloading", done, Math.Max(total, done)));
                    }
                    await output.FlushAsync(timeout.Token).ConfigureAwait(false);
                }
                actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new UpdateException(Tr("The download stalled. Check your connection and try again."));
            }
            catch (HttpRequestException error)
            {
                throw new UpdateException(Tr("The download was interrupted. Check your connection and try again."), error);
            }
            catch (IOException error)
            {
                throw new UpdateException(TrF($"The download was interrupted: {error.Message}"), error);
            }
            progress?.Report(new(/*tr*/ "Verifying", 1, 1));
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                throw new UpdateException(TrF($"The download does not match its published SHA-256 (expected {expected[..12]}…, got {actual[..12]}…). It was deleted and nothing was installed."));
            File.Move(partial, destination, overwrite: false);
            return actual;
        }
        finally { TryDelete(partial); }
    }

    private async Task<byte[]> ReadSmallAsync(Uri url, long limit, TimeSpan time, string accept, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(time);
        try
        {
            await using var input = await OpenAsync(url, accept, timeout.Token, cancel, out var length).ConfigureAwait(false);
            if (length > limit) throw new UpdateException(Tr("The update server sent an unexpectedly large response. It was refused."));
            using var memory = new MemoryStream();
            var buffer = new byte[1 << 14];
            int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + read > limit) throw new UpdateException(Tr("The update server sent an unexpectedly large response. It was refused."));
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UpdateException(Tr("The update server did not answer in time. Check your internet connection and try again."));
        }
        catch (IOException error) when (error is not FileNotFoundException and not DirectoryNotFoundException)
        {
            throw new UpdateException(Tr("The update server's answer was interrupted. Try again later."), error);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new UpdateException(TrF($"The test release list could not be found: {url.LocalPath}"), error);
        }
    }

    private Task<Stream> OpenAsync(Uri url, string accept, CancellationToken token, CancellationToken player, out long? length)
    {
        if (url.IsFile)
        {
            var file = new FileStream(url.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
            length = file.Length;
            return Task.FromResult<Stream>(file);
        }
        length = null;
        var pending = SendAsync(url, accept, token, player);
        // The length is only known after the headers arrive; callers re-check the streamed size.
        return pending;
    }

    private async Task<Stream> SendAsync(Uri url, string accept, CancellationToken token, CancellationToken player)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        if (accept.Contains("github", StringComparison.Ordinal)) request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!player.IsCancellationRequested) { throw new UpdateException(Tr("The update server did not answer in time. Check your internet connection and try again.")); }
        catch (HttpRequestException error) { throw new UpdateException(Tr("Could not reach the update server. Check your internet connection and try again."), error); }
        try
        {
            if (response.RequestMessage?.RequestUri is { } final) RequireAllowed(final);
            if (!response.IsSuccessStatusCode)
            {
                var limited = response.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0";
                if (limited || response.StatusCode == (HttpStatusCode)429)
                    throw new UpdateException(Tr("GitHub is limiting update checks from this network right now. Try again in a little while."));
                throw new UpdateException(TrF($"The update server answered {(int)response.StatusCode} {response.ReasonPhrase}. Try again later.")) { StatusCode = response.StatusCode };
            }
            if (response.Content.Headers.ContentLength is { } declared && declared > source.MaxDownloadBytes)
                throw new UpdateException(Tr("The download is larger than this launcher accepts. It was refused."));
            var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            return new ResponseStream(stream, response);
        }
        catch { response.Dispose(); throw; }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    public void Dispose() => http.Dispose();

    /// <summary>Keeps the response alive for exactly as long as its body stream.</summary>
    private sealed class ResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); response.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
