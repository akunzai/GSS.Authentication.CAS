using System;
using System.Globalization;
using System.Net.Http;
using System.Text;

namespace GSS.Authentication.CAS
{
    /// <summary>
    /// Limits for talking to the CAS server when the caller did not supply a configured <see cref="HttpClient"/>,
    /// and for the text of its answers that ends up in exception messages.
    /// </summary>
    internal static class BackchannelDefaults
    {
        private const int MaxMessageLength = 256;

        /// <summary>
        /// Creates a client with the same limits the authentication handlers give their back channel. A bare
        /// <see cref="HttpClient"/> buffers up to 2 GB of response and waits 100 seconds.
        /// https://learn.microsoft.com/dotnet/api/system.net.http.httpclient.maxresponsecontentbuffersize
        /// </summary>
        public static HttpClient CreateHttpClient()
        {
            return new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(60),
                MaxResponseContentBufferSize = 1024 * 1024 * 10 // 10 MB
            };
        }

        /// <summary>
        /// Makes text from a CAS response safe to put in an exception message, which applications commonly log:
        /// one line, no control characters, bounded length.
        /// </summary>
        public static string Describe(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;
            var source = text!.Trim();
            var length = Math.Min(source.Length, MaxMessageLength);
            // Do not cut a surrogate pair in half.
            if (length < source.Length && char.IsHighSurrogate(source[length - 1]))
                length--;
            var builder = new StringBuilder(length + 1);
            for (var i = 0; i < length; i++)
            {
                builder.Append(BreaksOrHidesText(source[i]) ? ' ' : source[i]);
            }

            if (source.Length > MaxMessageLength)
                builder.Append('…');
            return builder.ToString();
        }

        // Control characters, the Unicode line and paragraph separators (U+2028, U+2029) that some log viewers
        // break on, and format characters such as the bidirectional overrides.
        private static bool BreaksOrHidesText(char c)
        {
            if (char.IsControl(c))
                return true;
            var category = char.GetUnicodeCategory(c);
            return category == UnicodeCategory.LineSeparator
                   || category == UnicodeCategory.ParagraphSeparator
                   || category == UnicodeCategory.Format;
        }
    }
}
