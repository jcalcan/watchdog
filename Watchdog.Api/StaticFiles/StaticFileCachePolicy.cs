using Microsoft.AspNetCore.StaticFiles;

namespace Watchdog.Api.StaticFiles;

/// <summary>
/// Cache-Control policy for the built React client served from wwwroot.
///
/// Why this exists: without an explicit Cache-Control header, browsers
/// (notably iOS Safari / an installed iPhone PWA) heuristically cache
/// index.html based on Last-Modified and keep loading the previous hashed
/// JS bundle for hours after a deploy, so shipped UI never appears.
///
/// Policy:
///   - The app shell (index.html, including "/" and every SPA fallback
///     route), sw.js, and manifest.webmanifest are "no-cache": the client
///     may store them but must revalidate on every load. The ETag /
///     Last-Modified validators StaticFiles already emits keep that cheap
///     (a 304 when nothing changed).
///   - Hashed Vite output under /assets/ is immutable for a year: the
///     content hash in the file name changes whenever the content does,
///     so a cached copy can never go stale.
///   - Every other static file (icons, favicon, ...) has an unhashed,
///     stable name, so it gets the same revalidate-always "no-cache" as
///     the shell rather than risking heuristic caching of a replaced file.
/// </summary>
public static class StaticFileCachePolicy
{
    /// <summary>Revalidate on every load (ETag keeps unchanged files a 304).</summary>
    public const string NoCache = "no-cache";

    /// <summary>Cache forever; only safe for content-hashed file names.</summary>
    public const string Immutable = "public, max-age=31536000, immutable";

    /// <summary>
    /// The Cache-Control value for a static-file response.
    /// </summary>
    /// <param name="requestPath">
    /// The request path (e.g. "/assets/index-abc123.js"). For an SPA
    /// fallback request this is the client-side route, not the file path.
    /// </param>
    /// <param name="fileName">
    /// Name of the file actually being served (e.g. "index.html" for an SPA
    /// fallback route). Checked first so the shell is never immutable,
    /// even if a fallback route happens to sit under /assets/.
    /// </param>
    public static string CacheControlFor(string? requestPath, string? fileName = null)
    {
        if (IsAppShellFile(fileName))
        {
            return NoCache;
        }

        var path = string.IsNullOrEmpty(requestPath) ? "/" : requestPath;

        if (IsAppShellFile(FileNameOf(path)))
        {
            return NoCache;
        }

        if (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
            && path.Length > "/assets/".Length)
        {
            return Immutable;
        }

        // "/" (the default document), SPA fallback routes, and every other
        // unhashed static file: revalidate on every load.
        return NoCache;
    }

    /// <summary>
    /// StaticFileOptions applying <see cref="CacheControlFor"/> to every
    /// response. Use for both UseStaticFiles and the SPA fallback
    /// (MapFallbackToFile), so fallback routes serving index.html get
    /// "no-cache" too.
    /// </summary>
    public static StaticFileOptions CreateOptions() => new()
    {
        OnPrepareResponse = context =>
        {
            context.Context.Response.Headers.CacheControl =
                CacheControlFor(context.Context.Request.Path.Value, context.File.Name);
        },
    };

    private static bool IsAppShellFile(string? fileName) =>
        string.Equals(fileName, "index.html", StringComparison.OrdinalIgnoreCase)
        || string.Equals(fileName, "sw.js", StringComparison.OrdinalIgnoreCase)
        || string.Equals(fileName, "manifest.webmanifest", StringComparison.OrdinalIgnoreCase);

    private static string FileNameOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }
}
