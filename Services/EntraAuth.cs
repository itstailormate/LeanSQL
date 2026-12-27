using Azure.Core;
using Azure.Identity;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>
/// "Entra MFA" sign-in through the usual web browser of the user.
///
/// The built-in interactive mode of SqlClient uses the Windows account broker (WAM). WAM
/// fails behind many corporate proxies or TLS inspection ("NoNetwork"), also when browser sign-in
/// works. Thus, LeanSQL gets the token itself, the same as `az login`. It gives the token to the
/// driver through SqlConnection.AccessTokenCallback.
/// </summary>
public static class EntraAuth
{
    // One credential for each account. Thus, the user signs in one time for each app run, for all servers.
    private static readonly Dictionary<string, InteractiveBrowserCredential> Credentials = new(StringComparer.OrdinalIgnoreCase);
    private static InteractiveBrowserCredential? _lastUsed;

    /// <summary>
    /// For Azure Key Vault (Always Encrypted keys): uses again the account of the last SQL sign-in.
    /// Thus, an encrypted column usually does not need a second sign-in.
    /// </summary>
    public static TokenCredential KeyVaultCredential { get; } = new LastUsedCredential();

    /// <param name="loginHint">The account that the sign-in page selects first. It can be empty.</param>
    public static Func<SqlAuthenticationParameters, CancellationToken, Task<SqlAuthenticationToken>> CreateTokenCallback(string loginHint)
    {
        var credential = CredentialFor(loginHint.Trim());
        return async (parameters, ct) =>
        {
            var scope = parameters.Resource.TrimEnd('/') + "/.default";
            var request = new TokenRequestContext(new[] { scope }, tenantId: TenantOf(parameters.Authority));
            var token = await credential.GetTokenAsync(request, ct);
            _lastUsed = credential;
            return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
        };
    }

    /// <summary>
    /// The server refused the account. The next sign-in opens the browser again, and the user can select a different account there. Open
    /// connections keep their account.
    /// </summary>
    public static void Forget(string loginHint)
    {
        lock (Credentials) Credentials.Remove(loginHint.Trim());
    }

    internal static InteractiveBrowserCredential CredentialFor(string loginHint)
    {
        lock (Credentials)
        {
            if (!Credentials.TryGetValue(loginHint, out var credential))
            {
                var options = new InteractiveBrowserCredentialOptions();
                options.AdditionallyAllowedTenants.Add("*"); // the tenant of the server decides (refer to TenantOf)
                if (loginHint.Length > 0) options.LoginHint = loginHint;
                Credentials[loginHint] = credential = new InteractiveBrowserCredential(options);
            }
            return credential;
        }
    }

    /// <summary>"https://login.microsoftonline.com/&lt;tenant&gt;/" → "&lt;tenant&gt;". Returns null if there is no tenant.</summary>
    private static string? TenantOf(string? authority)
    {
        if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri)) return null;
        var first = uri.AbsolutePath.Trim('/').Split('/')[0];
        return first.Length > 0 ? first : null;
    }

    private sealed class LastUsedCredential : TokenCredential
    {
        private static TokenCredential Current => _lastUsed ?? CredentialFor("");

        public override AccessToken GetToken(TokenRequestContext request, CancellationToken ct) =>
            Current.GetToken(SameSignIn(request), ct);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext request, CancellationToken ct) =>
            Current.GetTokenAsync(SameSignIn(request), ct);

        /// <summary>
        /// The same request, but without Continuous Access Evaluation (CAE). Azure.Identity keeps the sign-ins with CAE and
        /// without CAE apart. The SQL sign-in is without CAE, but Key Vault asks with CAE. Thus, the browser opened again.
        /// </summary>
        private static TokenRequestContext SameSignIn(TokenRequestContext request) =>
            new(request.Scopes, parentRequestId: request.ParentRequestId, claims: request.Claims, tenantId: request.TenantId,
                isCaeEnabled: false);
    }
}
