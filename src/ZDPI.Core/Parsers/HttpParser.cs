using System.Text;

namespace ZDPI.Core.Parsers;

public class HttpInfo
{
    public bool IsHttpRequest { get; set; }
    public string? Method { get; set; }
    public string? Host { get; set; }
    public int HostHeaderOffset { get; set; } = -1;
    public int HostHeaderLength { get; set; } = 0;
}

public static class HttpParser
{
    // Pre-encoded byte prefixes for HTTP method detection (fast span comparison, zero alloc)
    private static readonly (byte[] Bytes, string Name)[] MethodPrefixes =
    [
        (Encoding.ASCII.GetBytes("GET "), "GET"),
        (Encoding.ASCII.GetBytes("POST "), "POST"),
        (Encoding.ASCII.GetBytes("HEAD "), "HEAD"),
        (Encoding.ASCII.GetBytes("PUT "), "PUT"),
        (Encoding.ASCII.GetBytes("DELETE "), "DELETE"),
        (Encoding.ASCII.GetBytes("OPTIONS "), "OPTIONS"),
        (Encoding.ASCII.GetBytes("CONNECT "), "CONNECT"),
        (Encoding.ASCII.GetBytes("TRACE "), "TRACE"),
        (Encoding.ASCII.GetBytes("PATCH "), "PATCH"),
    ];

    // "\r\n" and "host:" as static byte sequences for span scanning (no alloc)
    private static readonly byte[] CrLf = [(byte)'\r', (byte)'\n'];
    private static readonly byte[] HostLabel = [(byte)'h', (byte)'o', (byte)'s', (byte)'t', (byte)':'];

    public static bool TryParseHttpRequest(ReadOnlySpan<byte> payload, out HttpInfo info)
    {
        info = new HttpInfo();
        if (payload.Length < 10) return false;

        // Detect HTTP method by matching byte prefix (zero allocation)
        string? matchedMethod = null;
        foreach (var (bytes, name) in MethodPrefixes)
        {
            if (payload.StartsWith(bytes))
            {
                matchedMethod = name;
                break;
            }
        }

        if (matchedMethod == null) return false;

        info.IsHttpRequest = true;
        info.Method = matchedMethod;

        // Scan for "\r\n" followed by "Host:" using byte-level search.
        // Maximum 2048 bytes — beyond that we give up (Host: won't appear further).
        int searchEnd = Math.Min(payload.Length, 2048);
        ReadOnlySpan<byte> searchSpan = payload.Slice(0, searchEnd);

        int pos = 0;
        while (pos < searchSpan.Length - 1)
        {
            // Find next "\r\n"
            int crlfPos = searchSpan.Slice(pos).IndexOf(CrLf);
            if (crlfPos < 0) break;

            int lineStart = pos + crlfPos + 2; // position right after \r\n
            if (lineStart >= searchSpan.Length) break;

            // Check if this line starts with "Host:" (case-insensitive, no allocation)
            ReadOnlySpan<byte> remaining = searchSpan.Slice(lineStart);
            if (remaining.Length >= HostLabel.Length && StartsWithIgnoreCase(remaining, HostLabel))
            {
                // Skip "Host:" prefix, then any whitespace
                int valueStart = lineStart + HostLabel.Length;
                while (valueStart < searchSpan.Length && searchSpan[valueStart] == (byte)' ')
                    valueStart++;

                // Find end of this header line
                int lineEndRel = searchSpan.Slice(valueStart).IndexOf(CrLf);
                int valueEnd = lineEndRel < 0 ? searchSpan.Length : valueStart + lineEndRel;

                if (valueEnd > valueStart)
                {
                    // Decode only the hostname value string (not the entire 2 KB buffer)
                    info.Host = Encoding.ASCII.GetString(searchSpan.Slice(valueStart, valueEnd - valueStart)).Trim();
                    info.HostHeaderOffset = lineStart;
                    info.HostHeaderLength = valueEnd - lineStart + (lineEndRel < 0 ? 0 : 2);
                }

                break;
            }

            pos = lineStart;
        }

        return true;
    }

    /// <summary>
    /// Case-insensitive ASCII prefix check against a lower-case <paramref name="prefix"/>.
    /// No string allocation.
    /// </summary>
    private static bool StartsWithIgnoreCase(ReadOnlySpan<byte> span, ReadOnlySpan<byte> prefix)
    {
        if (span.Length < prefix.Length) return false;
        for (int i = 0; i < prefix.Length; i++)
        {
            byte b = span[i];
            // Convert uppercase ASCII to lowercase
            byte lower = b >= (byte)'A' && b <= (byte)'Z' ? (byte)(b | 0x20) : b;
            if (lower != prefix[i]) return false;
        }
        return true;
    }
}
