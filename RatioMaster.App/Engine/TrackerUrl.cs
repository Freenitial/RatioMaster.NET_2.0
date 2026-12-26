namespace RatioMaster.Engine;

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RatioMaster.Localization;
using RatioMaster.Models;

/// <summary>The counters and identity one announce reports.</summary>
internal sealed class AnnounceParameters
{
    internal required byte[] InfoHash { get; init; }
    internal required string PeerId { get; init; }
    internal required string Port { get; init; }

    /// <summary>started, completed, stopped, or empty for a regular update.</summary>
    internal string Event { get; init; } = string.Empty;
    internal long Uploaded { get; init; }
    internal long Downloaded { get; init; }
    internal long Left { get; init; }
    internal required string Key { get; init; }
    internal required string NumWant { get; init; }

    /// <summary>The "tracker id" of an earlier response, sent back when it is not empty.</summary>
    internal string TrackerId { get; init; } = string.Empty;

    /// <summary>Public addresses written as ipv4=/ipv6=, for the clients that do so.</summary>
    internal IReadOnlyList<IPAddress> Addresses { get; init; } = [];
}

/// <summary>
/// Tracker URLs, kept byte for byte as the torrent gives them: <see cref="Uri"/> would decode some percent sequences,
/// and a passkey or a signature is compared as text. Everything here is pure, so tests can pin every request.
/// </summary>
internal static class TrackerUrl
{
    private const string AnnouncePage = "announce";

    /// <summary>The announce URL exactly as the emulated client writes it.</summary>
    internal static string Announce(string tracker, ClientProfile profile, AnnounceParameters announce)
    {
        string Escape(string value) => ClientEncoding.Escape(value, upperCase: false, profile.Unreserved);
        string query = profile.Query
            .Replace("{infohash}", InfoHash(announce.InfoHash, profile))
            .Replace("{peerid}", profile.EncodePeerId(announce.PeerId))
            .Replace("{port}", announce.Port)
            .Replace("{uploaded}", announce.Uploaded.ToString(CultureInfo.InvariantCulture))
            .Replace("{downloaded}", announce.Downloaded.ToString(CultureInfo.InvariantCulture))
            .Replace("{left}", announce.Left.ToString(CultureInfo.InvariantCulture))
            .Replace("{key}", Escape(announce.Key))
            .Replace("{numwant}", Escape(announce.NumWant))
            .Replace("{event}", announce.Event.Length == 0 ? string.Empty : "&event=" + announce.Event);
        string url = AppendQuery(tracker, query);
        if (announce.TrackerId.Length > 0) url = SetParameter(url, "trackerid", Escape(announce.TrackerId));
        foreach (IPAddress address in announce.Addresses)
            url += (address.AddressFamily == AddressFamily.InterNetwork ? "&ipv4=" : "&ipv6=")
                + ClientEncoding.Escape(address.ToString(), profile.HashUpperCase, profile.Unreserved);
        return url;
    }

    /// <summary>
    /// The scrape URL of a tracker, or null when it has none: by convention the last part of the path starts with
    /// "announce", which "scrape" replaces.
    /// </summary>
    internal static string? Scrape(string tracker, ClientProfile profile, byte[] infoHash)
    {
        string url = WithoutFragment(tracker);
        int query = url.IndexOf('?');
        int page = url.LastIndexOf('/', query < 0 ? url.Length - 1 : query) + 1;
        if (page <= AuthorityStart(url) || string.Compare(url, page, AnnouncePage, 0, AnnouncePage.Length, StringComparison.OrdinalIgnoreCase) != 0) return null;
        return AppendQuery(url[..page] + "scrape" + url[(page + AnnouncePage.Length)..], "info_hash=" + InfoHash(infoHash, profile));
    }

    private static string InfoHash(byte[] hash, ClientProfile profile) =>
        ClientEncoding.Escape(Encoding.Latin1.GetString(hash), profile.HashUpperCase, profile.Unreserved);

    /// <summary>
    /// Like libtorrent and Transmission, an existing query is always followed by '&amp;', even when the URL already
    /// ends with '?' or '&amp;'.
    /// </summary>
    private static string AppendQuery(string url, string query)
    {
        url = WithoutFragment(url);
        return query.Length == 0 ? url : url + (url.Contains('?') ? "&" : "?") + query;
    }

    /// <summary>Replaces a parameter where it stands, or appends it.</summary>
    private static string SetParameter(string url, string name, string value)
    {
        string assignment = name + "=" + value;
        int start = url.IndexOf('?') + 1;
        if (start == 0) return AppendQuery(url, assignment);
        List<string> parameters = [];
        bool replaced = false;
        foreach (string parameter in url[start..].Split('&'))
        {
            if (parameter != name && !parameter.StartsWith(name + "=", StringComparison.Ordinal)) parameters.Add(parameter);
            else if (!replaced)
            {
                parameters.Add(assignment);
                replaced = true;
            }
        }
        return replaced ? url[..start] + string.Join('&', parameters) : AppendQuery(url, assignment);
    }

    /// <summary>
    /// What two URLs of one tracker have in common: scheme and host in lower case, no default port, no fragment. The
    /// path and the query stay as they are, since they often hold the passkey of an account. Text without a usable host,
    /// such as an address being typed, stays as it is.
    /// </summary>
    internal static string Normalize(string url)
    {
        string value = WithoutFragment(url).Trim();
        int authority = AuthorityStart(value);
        if (authority < 0 || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !TryHost(uri, out string host)) return value;
        int rest = value.IndexOfAny(['/', '?'], authority);
        bool defaultPort = uri.IsDefaultPort || (uri.Scheme == "udp" && uri.Port < 0);
        return uri.Scheme + "://" + host.ToLowerInvariant()
            + (defaultPort ? string.Empty : ":" + uri.Port.ToString(CultureInfo.InvariantCulture))
            + (rest < 0 ? "/" : value[rest..]);
    }

    /// <summary>Whether a session can announce to this URL; one that cannot would only fail again at each announce.</summary>
    internal static bool IsUsable(string url, out string scheme)
    {
        if (TryParse(url, out scheme, out _, out _, out _)) return true;
        scheme = "udp";
        return !HasUnsafeCharacter(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == scheme
            && AuthorityStart(url) >= 0 && uri.UserInfo.Length == 0 && TryHost(uri, out _);
    }

    /// <summary>The host as DNS knows it; false for a name no server can have, which <see cref="Uri"/> only refuses here.</summary>
    private static bool TryHost(Uri uri, out string host)
    {
        try { host = uri.IdnHost; }
        catch (UriFormatException) { host = string.Empty; }
        return host.Length > 0;
    }

    /// <summary>"host:port" as a Host header or a CONNECT request writes it.</summary>
    internal static string Authority(string host, int port, int defaultPort = -1) =>
        (host.Contains(':') ? "[" + host + "]" : host) + (port == defaultPort ? string.Empty : ":" + port.ToString(CultureInfo.InvariantCulture));

    /// <summary>Splits an HTTP(S) URL into what a connection and a request line need.</summary>
    internal static bool TryParse(string url, out string scheme, out string host, out int port, out string pathAndQuery)
    {
        scheme = host = string.Empty;
        port = 0;
        pathAndQuery = "/";
        if (HasUnsafeCharacter(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) || parsed.Scheme is not ("http" or "https")
            || parsed.UserInfo.Length > 0 || parsed.Port is < 1 or > 65535) return false;
        int authority = AuthorityStart(url);
        if (authority < 0 || !TryHost(parsed, out string name)) return false;
        scheme = parsed.Scheme;
        host = name.Trim('[', ']');
        port = parsed.Port;
        int end = url.IndexOfAny(['/', '?', '#'], authority);
        if (end >= 0)
        {
            pathAndQuery = WithoutFragment(url[end..]);
            if (!pathAndQuery.StartsWith('/')) pathAndQuery = "/" + pathAndQuery;
        }
        return host.Length > 0;
    }

    /// <summary>Resolves relative references without re-escaping percent sequences or reordering queries.</summary>
    internal static string ResolveRedirect(string current, string location)
    {
        if (HasUnsafeCharacter(location)) throw new IOException(Strings.HttpInvalidCharactersTrackerRedirect);
        string reference = WithoutFragment(location);
        if (Uri.TryCreate(reference, UriKind.Absolute, out Uri? absolute) && absolute.Scheme is "http" or "https") return reference;
        if (!TryParse(current, out _, out _, out _, out string originalTarget)) throw new IOException(Strings.HttpInvalidRedirectBaseUrl);
        int authority = AuthorityStart(current);
        if (reference.StartsWith("//", StringComparison.Ordinal)) return current[..(authority - 2)] + reference;
        int authorityEnd = current.IndexOfAny(['/', '?', '#'], authority);
        string origin = authorityEnd < 0 ? current : current[..authorityEnd];
        if (reference.Length == 0) return origin + originalTarget;
        (string path, _) = SplitQuery(originalTarget);
        if (reference[0] == '?') return origin + path + reference;
        int colon = reference.IndexOf(':');
        int slash = reference.IndexOfAny(['/', '?']);
        if (colon >= 0 && (slash < 0 || colon < slash)) throw new IOException(Strings.HttpUnsupportedTrackerRedirectProtocol);
        (string targetPath, string query) = SplitQuery(reference[0] == '/' ? reference : path[..(path.LastIndexOf('/') + 1)] + reference);
        return origin + RemoveDotSegments(targetPath) + query;
    }

    /// <summary>Applies "." and ".." as RFC 3986 (section 5.2.4) does; the path starts with '/'.</summary>
    private static string RemoveDotSegments(string path)
    {
        List<string> segments = [];
        string[] parts = path.Split('/');
        for (int index = 1; index < parts.Length; index++)
        {
            bool dots = parts[index] is "." or "..";
            if (parts[index] == ".." && segments.Count > 0) segments.RemoveAt(segments.Count - 1);
            if (!dots) segments.Add(parts[index]);
            else if (index == parts.Length - 1) segments.Add(string.Empty);
        }
        return "/" + string.Join('/', segments);
    }

    private static (string Path, string Query) SplitQuery(string target)
    {
        int query = target.IndexOf('?');
        return query < 0 ? (target, string.Empty) : (target[..query], target[query..]);
    }

    /// <summary>The index after "://", or -1.</summary>
    private static int AuthorityStart(string url)
    {
        int separator = url.IndexOf("://", StringComparison.Ordinal);
        return separator < 0 ? -1 : separator + 3;
    }

    /// <summary>Characters that would break the request line, or that programs read in different ways.</summary>
    private static bool HasUnsafeCharacter(string url) => url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\');

    private static string WithoutFragment(string url)
    {
        int fragment = url.IndexOf('#');
        return fragment < 0 ? url : url[..fragment];
    }
}
