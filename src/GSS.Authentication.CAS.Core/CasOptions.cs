namespace GSS.Authentication.CAS
{
    public class CasOptions : ICasOptions, ICasRenewOptions
    {
        public string AuthenticationType { get; set; } = CasDefaults.AuthenticationType;

        public string CasServerUrlBase { get; set; } = default!;

        /// <inheritdoc />
        public bool Renew { get; set; }
    }
}
