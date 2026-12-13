using System.Text.Json;
using Microsoft.AspNetCore.Identity;

namespace NebimLab.Api.Security;

internal sealed record LocalPanelAccount(string UserName, string Role, string PasswordHash);

internal sealed class LocalPanelAccounts(IConfiguration configuration)
{
    private readonly string path = Path.GetFullPath(configuration["LocalPanel:AccountsFile"] ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NebimLab", "panel-accounts.json"));
    private readonly PasswordHasher<LocalPanelAccount> hasher = new();
    private readonly Lazy<LocalPanelAccount> dummy = new(() =>
    {
        var account = new LocalPanelAccount("dummy", "", "");
        return account with { PasswordHash = new PasswordHasher<LocalPanelAccount>().HashPassword(account, Guid.NewGuid().ToString()) };
    });

    internal bool IsConfigured => File.Exists(path);

    internal async Task<LocalPanelAccount?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
    {
        LocalPanelAccount? account = null;
        if (IsConfigured)
        {
            await using var file = File.OpenRead(path);
            var accounts = await JsonSerializer.DeserializeAsync<LocalPanelAccount[]>(file, cancellationToken: cancellationToken);
            account = accounts?.SingleOrDefault(value => value.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase));
        }

        var checkedAccount = account ?? dummy.Value;
        var result = hasher.VerifyHashedPassword(checkedAccount, checkedAccount.PasswordHash, password);
        return result == PasswordVerificationResult.Failed ? null : account;
    }

    internal async Task<LocalPanelAccount?> CreateFirstAdminAsync(string userName, string password, CancellationToken cancellationToken)
    {
        if (IsConfigured)
        {
            return null;
        }

        var account = new LocalPanelAccount(userName, ApiSecurity.Admin, "");
        account = account with { PasswordHash = hasher.HashPassword(account, password) };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(file, new[] { account }, cancellationToken: cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();

            // Publish the completed file only if another request has not completed setup.
            File.Move(pending, path, overwrite: false);
            return account;
        }
        catch (IOException) when (IsConfigured)
        {
            return null;
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
