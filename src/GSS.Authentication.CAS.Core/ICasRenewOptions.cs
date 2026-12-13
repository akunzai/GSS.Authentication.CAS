namespace GSS.Authentication.CAS
{
    /// <summary>
    /// Implemented by options that can require re-authentication with primary credentials. A ticket validator
    /// whose options implement it sends <c>renew=true</c> with the validation request when
    /// <see cref="Renew"/> is set.
    /// </summary>
    /// <remarks>
    /// Kept apart from <see cref="ICasOptions"/> so that existing implementations of that interface keep
    /// compiling.
    /// </remarks>
    public interface ICasRenewOptions
    {
        /// <summary>
        /// Whether the user must have presented primary credentials for the ticket to validate.
        /// </summary>
        bool Renew { get; }
    }
}
