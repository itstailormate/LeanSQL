using Azure.Core;
using Azure.Identity;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>
/// "Entra MFA" sign-in through the user's normal web browser.
///
/// SqlClient's built-in interactive mode goes through the Windows account broker (WAM), which
/// fails behind many corporate proxies / TLS inspection ("NoNetwork") even when browser sign-in
/// works. So LeanSQL gets the token itself, the same way `az login` does, and hands it to the
/// driver through SqlConnection.AccessTokenCallback.
/// </summary>
public static class EntraAuth
{
    // One credential per account, so the user signs in once per app run, whatever the number of servers.
    private static readonly Dictionary<string, InteractiveBrowserCredential> Credentials = new(StringComparer.OrdinalIgnoreCase);
    private static InteractiveBrowserCredential? _lastUsed;

    /// <summary>
    /// For Azure Key Vault (Always Encrypted keys): reuses the account last used for a SQL sign-in,
    /// so opening an encrypted column normally needs no second sign-in.
    /// </summary>
    public static TokenCredential KeyVaultCredential { get; } = new LastUsedCredential();

    /// <param name="loginHint">The account to pre-select in the sign-in page; may be empty.</param>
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

    private static InteractiveBrowserCredential CredentialFor(string loginHint)
    {
        lock (Credentials)
        {
            if (!Credentials.TryGetValue(loginHint, out var credential))
            {
                var options = new InteractiveBrowserCredentialOptions();
                options.AdditionallyAllowedTenants.Add("*"); // the server's tenant decides, see TenantOf
                if (loginHint.Length > 0) options.LoginHint = loginHint;
                Credentials[loginHint] = credential = new InteractiveBrowserCredential(options);
            }
            return credential;
        }
    }

    /// <summary>"https://login.microsoftonline.com/&lt;tenant&gt;/" → "&lt;tenant&gt;" (null if absent).</summary>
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
            Current.GetToken(request, ct);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext request, CancellationToken ct) =>
            Current.GetTokenAsync(request, ct);
    }
}
