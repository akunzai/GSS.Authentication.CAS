using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.Owin;
using Microsoft.Owin.Logging;
using Microsoft.Owin.Security.Cookies;
using Owin;

namespace GSS.Authentication.CAS.Owin
{
    /// <summary>
    /// Handles the CAS back-channel Single Sign-Out notification: parses the SAML-like <c>logoutRequest</c> the
    /// CAS server POSTs, and removes the matching entry (keyed by the CAS service ticket, i.e. SAML
    /// <c>SessionIndex</c>) from <see cref="IAuthenticationSessionStore"/>.
    /// </summary>
    /// <remarks>
    /// For this to actually end an already-signed-in cookie session, the same
    /// <see cref="IAuthenticationSessionStore"/> instance must also be assigned to
    /// <see cref="CookieAuthenticationOptions.SessionStore"/>, and <see cref="CasAuthenticationOptions.SaveTokens"/>
    /// must be <see langword="true"/> (so the service ticket is available to key the store by). When wired that
    /// way, removing the store entry takes effect on the very next request that presents the cookie — cookie
    /// authentication looks the ticket up in the store on every request, so there's no polling interval or
    /// caching delay to wait out.
    /// <para>
    /// Without that wiring (the default), the cookie itself carries the full encrypted ticket rather than a
    /// store key, so cookie authentication never consults the store at all — removing an entry here has no
    /// effect on an already-issued cookie, which then simply remains valid until it expires or is re-issued.
    /// </para>
    /// </remarks>
    public class CasSingleLogoutMiddleware : OwinMiddleware
    {
        private const string RequestContentType = "application/x-www-form-urlencoded";
        private const string LogoutRequest = "logoutRequest";

        // A logout request is a few hundred bytes. This middleware sees every form post of the application and
        // Katana reads a form into memory without a limit of its own, so anything larger is left alone.
        private const int MaxFormLength = 1024 * 1024;
        private static readonly XmlNamespaceManager _xmlNamespaceManager = InitializeXmlNamespaceManager();
        private static readonly XmlReaderSettings XmlReaderSettings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };
        private readonly IAuthenticationSessionStore _store;
        private readonly ILogger _logger;
        private readonly CasSingleLogoutOptions _options;

        public CasSingleLogoutMiddleware(
            OwinMiddleware next,
            IAppBuilder app,
            IAuthenticationSessionStore store,
            CasSingleLogoutOptions? options = null
        ) : base(next)
        {
            _logger = app.CreateLogger<CasSingleLogoutMiddleware>();
            _store = store;
            _options = options ?? new CasSingleLogoutOptions();
        }

        public override async Task Invoke(IOwinContext context)
        {
            if (context.Request.Method.Equals(HttpMethod.Post.Method, StringComparison.OrdinalIgnoreCase)
                && IsFormUrlEncoded(context.Request.ContentType)
                && IsTrusted(context)
                && await IsWithinFormLimitAsync(context).ConfigureAwait(false))
            {
                var formData = await context.Request.ReadFormAsync().ConfigureAwait(false);
                if (context.Request.Body is ReadAheadStream replay)
                {
                    // Give the application the body this middleware read ahead, from its first byte.
                    replay.Rewind();
                }

                var logoutRequest = formData.FirstOrDefault(x => x.Key == LogoutRequest).Value?[0] ?? string.Empty;
                if (!string.IsNullOrEmpty(logoutRequest))
                {
                    var serviceTicket = ExtractServiceTicketFromLogoutRequest(logoutRequest);
                    if (!string.IsNullOrEmpty(serviceTicket))
                    {
                        await _store.RemoveAsync(serviceTicket).ConfigureAwait(false);
                    }
                }
            }

            await Next.Invoke(context).ConfigureAwait(false);
        }

        private async Task<bool> IsWithinFormLimitAsync(IOwinContext context)
        {
            var declared = context.Request.Headers.Get("Content-Length");
            if (long.TryParse(declared, NumberStyles.None, CultureInfo.InvariantCulture, out var contentLength))
            {
                if (contentLength <= MaxFormLength)
                {
                    return true;
                }

                _logger.WriteVerbose($"Ignored a form POST of {contentLength} bytes: too large to be a logout request.");
                return false;
            }

            // No declared length (chunked transfer): read ahead up to the limit, then hand the application a body
            // that still starts at the first byte.
            var body = context.Request.Body;
            var readAhead = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            // One byte past the limit is enough to know the body is too large.
            while (readAhead.Length <= MaxFormLength
                   && (read = await body.ReadAsync(chunk, 0,
                           (int)Math.Min(chunk.Length, MaxFormLength + 1 - readAhead.Length),
                           context.Request.CallCancelled)
                       .ConfigureAwait(false)) > 0)
            {
                readAhead.Write(chunk, 0, read);
            }

            readAhead.Position = 0;
            context.Request.Body = new ReadAheadStream(readAhead, body);
            if (readAhead.Length <= MaxFormLength)
            {
                return true;
            }

            _logger.WriteVerbose("Ignored a form POST without a declared length: too large to be a logout request.");
            return false;
        }

        private bool IsTrusted(IOwinContext context)
        {
            if (_options.IsTrustedRequest(context))
            {
                return true;
            }

            // Verbose, not warning: with a source filter every ordinary form post of the application ends up
            // here. Turn this source up when Single Sign-Out stops working, to see whether notifications are refused.
            _logger.WriteVerbose($"Ignored a form POST from {context.Request.RemoteIpAddress}: IsTrustedRequest returned false.");
            return false;
        }

        /// <summary>
        /// Compares the media type only, so a header carrying parameters (<c>; charset=UTF-8</c>) still matches.
        /// </summary>
        private static bool IsFormUrlEncoded(string? contentType)
        {
            return MediaTypeHeaderValue.TryParse(contentType, out var parsed)
                   && string.Equals(parsed.MediaType, RequestContentType, StringComparison.OrdinalIgnoreCase);
        }

        private string ExtractServiceTicketFromLogoutRequest(string text)
        {
            try
            {
                // A logout request never carries a DTD. Refusing one keeps entity expansion and external
                // references away from input that anyone can send.
                // https://learn.microsoft.com/dotnet/api/system.xml.xmlreadersettings.dtdprocessing
                using var reader = XmlReader.Create(new StringReader(text), XmlReaderSettings);
                var doc = XDocument.Load(reader);
                var nav = doc.CreateNavigator();
                /*
                <samlp:LogoutRequest 
                xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol" 
                xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" 
                ID="[RANDOM ID]" 
                Version="2.0" 
                IssueInstant="[CURRENT DATE/TIME]">
                  <saml:NameID>@NOT_USED@</saml:NameID>
                  <samlp:SessionIndex>[SESSION IDENTIFIER]</samlp:SessionIndex>
                </samlp:LogoutRequest>
                */
                var node = nav.SelectSingleNode("samlp:LogoutRequest/samlp:SessionIndex/text()", _xmlNamespaceManager);
                if (node != null)
                {
                    return node.Value;
                }
            }
            catch (XmlException e)
            {
                _logger.WriteWarning(e.Message, e);
            }

            return string.Empty;
        }

        private static XmlNamespaceManager InitializeXmlNamespaceManager()
        {
            var namespaceManager = new XmlNamespaceManager(new NameTable());
            namespaceManager.AddNamespace("samlp", "urn:oasis:names:tc:SAML:2.0:protocol");
            return namespaceManager;
        }

        /// <summary>
        /// Replays the bytes already read from a request body, then continues with the rest of it.
        /// </summary>
        private sealed class ReadAheadStream : Stream
        {
            private readonly Stream _readAhead;
            private readonly Stream _rest;

            public ReadAheadStream(Stream readAhead, Stream rest)
            {
                _readAhead = readAhead;
                _rest = rest;
            }

            public void Rewind() => _readAhead.Position = 0;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var read = _readAhead.Read(buffer, offset, count);
                return read > 0 ? read : _rest.Read(buffer, offset, count);
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count,
                CancellationToken cancellationToken)
            {
                var read = _readAhead.Read(buffer, offset, count);
                return read > 0
                    ? read
                    : await _rest.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
