using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;

namespace GSS.Authentication.CAS.Security
{
    public class CasPrincipal : ClaimsPrincipal, ICasPrincipal
    {
        protected IEnumerable<string>? roles;

        public CasPrincipal(Assertion assertion, string authenticationType) : this(assertion, authenticationType, null) { }

        public CasPrincipal(Assertion assertion, string authenticationType, IEnumerable<string>? roles)
        : base(new CasIdentity(assertion, authenticationType))
        {
            Assertion = assertion ?? throw new ArgumentNullException(nameof(assertion));
            this.roles = roles;
        }

        public Assertion Assertion { get; protected set; }

        /// <summary>
        /// Returns <see langword="true"/> when <paramref name="role"/> is one of the roles given to the
        /// constructor, or equals a value of <em>any</em> attribute the CAS server released.
        /// </summary>
        /// <remarks>
        /// Every attribute counts, not only one that holds roles. If the CAS server releases an attribute whose
        /// value the user can choose (a display name, a nickname), that user can pass a role check by setting it
        /// to the role's name. Do not authorize with this method unless every released attribute is controlled by
        /// the identity provider; map the attribute that really holds roles to role claims in
        /// <c>OnCreatingTicket</c> instead and check those.
        /// </remarks>
        public override bool IsInRole(string role)
        {
            return roles?.Contains(role) == true || Assertion.Attributes.Keys.Any(attr => Assertion.Attributes[attr].Contains(role));
        }
    }
}
