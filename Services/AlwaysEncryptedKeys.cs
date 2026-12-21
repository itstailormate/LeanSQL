using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlClient.AlwaysEncrypted.AzureKeyVaultProvider;

namespace LeanSQL.Services;

/// <summary>
/// Where Always Encrypted column master keys can live. The Windows certificate store works out
/// of the box; Azure Key Vault needs its provider registered once per process, with a credential
/// that signs in through the browser the first time a key is needed.
/// </summary>
public static class AlwaysEncryptedKeys
{
    public static void Register()
    {
        var keyVault = new SqlColumnEncryptionAzureKeyVaultProvider(EntraAuth.KeyVaultCredential);
        SqlConnection.RegisterColumnEncryptionKeyStoreProviders(
            new Dictionary<string, SqlColumnEncryptionKeyStoreProvider>
            {
                [SqlColumnEncryptionAzureKeyVaultProvider.ProviderName] = keyVault
            });
    }
}
