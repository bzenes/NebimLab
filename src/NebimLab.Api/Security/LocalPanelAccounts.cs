using System.Text.Json;
using Microsoft.AspNetCore.Identity;

namespace NebimLab.Api.Security;

internal sealed record LocalPanelAccount(string UserName, string Role, string PasswordHash, string? Revision = null);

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

    private readonly SemaphoreSlim writes = new(1, 1);

    internal async Task<List<LocalPanelAccount>> ReadAsync(CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return await JsonSerializer.DeserializeAsync<List<LocalPanelAccount>>(file, cancellationToken: token)
            ?? throw new InvalidDataException("Invalid account list.");
    }

    internal async Task<bool> IsCurrentAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken token)
    {
        if (!IsConfigured) return false;
        var accounts = await ReadAsync(token);
        return accounts.Any(a => a.UserName == user.Identity?.Name && user.IsInRole(a.Role) &&
            user.FindFirst("revision")?.Value == (a.Revision ?? "initial"));
    }

    internal async Task<IResult> ChangeAsync(HttpContext context, string name, string? role,
        string? password, bool create, CancellationToken token)
    {
        await writes.WaitAsync(token);
        try
        {
            using var handle = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            if (!await IsCurrentAsync(context.User, token)) return Results.Unauthorized();
            var accounts = await ReadAsync(token);
            var index = accounts.FindIndex(a => string.Equals(a.UserName, name, StringComparison.OrdinalIgnoreCase));
            if (create && index >= 0) return Results.Problem(statusCode: 409, detail: "Kullanıcı adı kullanımda.");
            if (!create && index < 0) return Results.Problem(statusCode: 404, detail: "Kullanıcı bulunamadı.");
            if (string.Equals(name, context.User.Identity?.Name, StringComparison.OrdinalIgnoreCase))
                return Results.Problem(statusCode: 409, detail: "Kendi hesabını bu ekrandan değiştiremezsin.");

            if (role is null)
            {
                accounts.RemoveAt(index);
            }
            else
            {
                var account = create ? new LocalPanelAccount(name, role, "") : accounts[index];
                account = account with { Role = role, Revision = Guid.NewGuid().ToString("N") };
                if (password is not null)
                    account = account with { PasswordHash = hasher.HashPassword(account, password) };
                if (create) accounts.Add(account);
                else accounts[index] = account;
            }

            var pending = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await JsonSerializer.SerializeAsync(file, accounts, cancellationToken: token);
                token.ThrowIfCancellationRequested();
                File.Replace(pending, path, null);
            }
            finally
            {
                File.Delete(pending);
            }
            return Results.NoContent();
        }
        finally
        {
            writes.Release();
        }
    }

    internal bool IsConfigured => File.Exists(path);

    internal async Task<LocalPanelAccount?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
    {
        LocalPanelAccount? account = null;
        if (IsConfigured)
        {
            var accounts = await ReadAsync(cancellationToken);
            account = accounts.SingleOrDefault(value => value.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase));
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
