using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlClient.AlwaysEncrypted.AzureKeyVaultProvider;

namespace LeanSQL.Services;

/// <summary>
/// The locations for Always Encrypted column master keys. The Windows certificate store works
/// without more setup. Azure Key Vault needs its provider registered one time for each process. The provider uses a credential
/// that signs in through the browser the first time that the app needs a key.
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
