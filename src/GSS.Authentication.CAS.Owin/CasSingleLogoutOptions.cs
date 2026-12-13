using System;
using Microsoft.Owin;

namespace GSS.Authentication.CAS.Owin
{
    /// <summary>
    /// Configuration options for <see cref="CasSingleLogoutMiddleware"/>.
    /// </summary>
    public class CasSingleLogoutOptions
    {
        private Func<IOwinContext, bool> _isTrustedRequest = _ => true;

        /// <summary>
        /// Called for every incoming request before it's treated as a genuine CAS back-channel logout
        /// notification. Return <see langword="false"/> to ignore the request without removing anything from
        /// the ticket store.
        /// </summary>
        /// <remarks>
        /// The CAS protocol defines the back-channel logout as "fire and forget" with no signature or
        /// authentication mechanism of its own (CAS Protocol Specification §2.3.3), so this is a client-side
        /// hardening hook, not a protocol guarantee. Defaults to trusting every request, matching prior behavior.
        /// <para>
        /// Example: restrict to requests originating from the configured CAS server's host, resolved once at
        /// startup:
        /// <code>
        /// var trustedAddresses = await Dns.GetHostAddressesAsync(new Uri(casServerUrlBase).Host);
        /// options.IsTrustedRequest = context =&gt;
        /// {
        ///     if (!IPAddress.TryParse(context.Request.RemoteIpAddress, out var remote))
        ///         return false;
        ///     // On a dual-stack socket an IPv4 caller shows up as ::ffff:a.b.c.d
        ///     return trustedAddresses.Contains(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
        /// };
        /// </code>
        /// The addresses are a snapshot: resolve them again when the CAS server's address can change. A refused
        /// request is logged at verbose level by <see cref="CasSingleLogoutMiddleware"/>.
        /// </para>
        /// </remarks>
        /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
        public Func<IOwinContext, bool> IsTrustedRequest
        {
            get => _isTrustedRequest;
            set => _isTrustedRequest = value ?? throw new ArgumentNullException(nameof(value));
        }
    }
}
