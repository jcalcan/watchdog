using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using Watchdog.Api.StaticFiles;

namespace Watchdog.Tests.StaticFiles;

/// <summary>
/// The installed PWA must never heuristically cache the app shell: without
/// an explicit Cache-Control, iOS kept serving the previous index.html
/// (and therefore the previous hashed JS bundle) hours after a deploy.
/// The shell revalidates on every load; hashed /assets output is immutable.
/// </summary>
public class StaticFileCachePolicyTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/sw.js")]
    [InlineData("/manifest.webmanifest")]
    // SPA fallback routes serve index.html under a client-side path.
    [InlineData("/vault")]
    [InlineData("/vault/incidents/42")]
    // Other unhashed static files revalidate too (stable names).
    [InlineData("/icon-192.png")]
    [InlineData("/favicon.svg")]
    public void AppShellAndUnhashedFiles_RevalidateEveryLoad(string path)
    {
        Assert.Equal("no-cache", StaticFileCachePolicy.CacheControlFor(path));
    }

    [Theory]
    [InlineData("/assets/index-abc123.js")]
    [InlineData("/assets/index-abc123.css")]
    [InlineData("/assets/vendor-def456.js")]
    public void HashedAssets_AreImmutableForAYear(string path)
    {
        Assert.Equal(
            "public, max-age=31536000, immutable",
            StaticFileCachePolicy.CacheControlFor(path));
    }

    [Fact]
    public void SpaFallback_ServingIndexHtml_IsNoCache()
    {
        // MapFallbackToFile serves index.html for a client-side route: the
        // request path is the route, the file served is the shell.
        Assert.Equal(
            "no-cache",
            StaticFileCachePolicy.CacheControlFor("/vault/incidents/42", "index.html"));
    }

    [Fact]
    public void SpaFallback_UnderAssetsPath_StillNoCache()
    {
        // A stale bundle URL that no longer exists falls back to
        // index.html; the shell must never be marked immutable.
        Assert.Equal(
            "no-cache",
            StaticFileCachePolicy.CacheControlFor("/assets/index-old999.js", "index.html"));
    }

    [Theory]
    [InlineData("/", "index.html", "no-cache")]
    [InlineData("/index.html", "index.html", "no-cache")]
    [InlineData("/sw.js", "sw.js", "no-cache")]
    [InlineData("/manifest.webmanifest", "manifest.webmanifest", "no-cache")]
    [InlineData("/assets/index-abc123.js", "index-abc123.js",
        "public, max-age=31536000, immutable")]
    [InlineData("/vault/incidents/42", "index.html", "no-cache")]
    public void OnPrepareResponse_SetsCacheControlHeader(
        string path, string fileName, string expected)
    {
        var options = StaticFileCachePolicy.CreateOptions();
        Assert.NotNull(options.OnPrepareResponse);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = path;
        var context = new StaticFileResponseContext(
            httpContext, new FakeFileInfo(fileName));

        options.OnPrepareResponse!(context);

        Assert.Equal(
            new StringValues(expected),
            httpContext.Response.Headers.CacheControl);
    }

    private sealed class FakeFileInfo(string name) : IFileInfo
    {
        public bool Exists => true;
        public long Length => 0;
        public string? PhysicalPath => null;
        public string Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public bool IsDirectory => false;
        public Stream CreateReadStream() => Stream.Null;
    }
}
