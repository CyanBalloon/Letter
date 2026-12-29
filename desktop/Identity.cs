using Microsoft.Identity.Client;

namespace Letter;

internal record Profiles(string ClientId, Account[] Accounts);

internal sealed class Identity
{
    private static readonly string[] Scopes = ["User.Read", "Mail.ReadWrite", "Mail.Send"];
    private readonly Vault vault;
    private IPublicClientApplication? client;
    private string? activeId;
    private CancellationTokenSource? signingIn;
    private readonly SemaphoreSlim tokens = new(1, 1);
    private Profiles profiles;
    public Profiles Profiles => profiles;

    public Identity(Vault vault, string defaultClientId = "")
    {
        this.vault = vault;
        profiles = vault.Load<Profiles>("profiles") ?? new("", []);
        // An existing account must keep the registration that owns its token cache.
        if (profiles.Accounts.Length == 0 && (!Guid.TryParse(profiles.ClientId, out var saved) || saved == Guid.Empty))
        {
            var suggested = Environment.GetEnvironmentVariable("LETTER_CLIENT_ID");
            profiles = new(Guid.TryParse(suggested, out var id) && id != Guid.Empty ? id.ToString() : defaultClientId, []);
        }
    }

    private IPublicClientApplication Application(string clientId)
    {
        if (client != null && clientId == activeId) return client;
        var app = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, "common")
            .WithRedirectUri("http://localhost")
            .Build();
        var file = "msal-" + Guid.Parse(clientId).ToString("N");
        app.UserTokenCache.SetBeforeAccess(args =>
        {
            if (vault.Read(file) is { } raw) args.TokenCache.DeserializeMsalV3(raw, shouldClearExistingCache: true);
        });
        app.UserTokenCache.SetAfterAccess(args =>
        {
            if (args.HasStateChanged) vault.Write(file, args.TokenCache.SerializeMsalV3());
        });
        activeId = clientId;
        return client = app;
    }

    public void Cancel() => signingIn?.Cancel();

    public async Task<Account> Connect(string clientId, string expectedId, Func<string, Task<Contact>> profile, CancellationToken ct)
    {
        if (!Guid.TryParse(clientId, out var appId) || appId == Guid.Empty)
            throw new LetterException("Enter the Application (client) ID from your Microsoft registration.");
        if (signingIn != null) throw new LetterException("Sign-in is already open.");
        clientId = appId.ToString();
        if (profiles.Accounts.Length > 0 && clientId != profiles.ClientId)
            throw new LetterException("Use the same app registration for both mailboxes.");
        using var link = CancellationTokenSource.CreateLinkedTokenSource(ct);
        signingIn = link;
        link.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var app = Application(clientId);
            var auth = await app.AcquireTokenInteractive(Scopes)
                .WithPrompt(Prompt.SelectAccount)
                .WithUseEmbeddedWebView(false)
                .ExecuteAsync(link.Token);
            var id = auth.Account.HomeAccountId.Identifier;
            try
            {
                if (expectedId.Length > 0 && expectedId != id)
                    throw new LetterException("You selected a different Microsoft account. Choose the original account or use Add account.");
                var info = await profile(auth.AccessToken);
                link.Token.ThrowIfCancellationRequested();
                var account = new Account(id, info.Address, info.Name);
                var updated = profiles.Accounts.ToList();
                int index = updated.FindIndex(a => a.Id == account.Id);
                if (index >= 0) updated[index] = account;
                else updated.Add(account);
                var next = new Profiles(clientId, updated.ToArray());
                vault.Save("profiles", next);
                profiles = next;
                return account;
            }
            catch
            {
                // A cancelled or incorrect sign-in must not leave a newly acquired
                // account in the cache when it is absent from the account picker.
                if (!profiles.Accounts.Any(a => a.Id == id)) await app.RemoveAsync(auth.Account);
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            throw new LetterException("Microsoft sign-in was cancelled or timed out.", "cancelled");
        }
        finally { signingIn = null; }
    }

    public async Task<string> Access(string id, CancellationToken ct)
    {
        await tokens.WaitAsync(ct);
        try
        {
            if (!profiles.Accounts.Any(a => a.Id == id)) throw new LetterException("This account is no longer connected.", "auth");
            var app = Application(profiles.ClientId);
            var account = await app.GetAccountAsync(id);
            if (account is null) throw new LetterException("Sign in again to reconnect this account.", "auth");
            var result = await app.AcquireTokenSilent(Scopes, account).ExecuteAsync(ct);
            if (result.Account.HomeAccountId.Identifier != id)
                throw new LetterException("The signed-in account changed. Reconnect it from Settings.", "auth");
            return result.AccessToken;
        }
        catch (MsalUiRequiredException)
        {
            throw new LetterException("Microsoft needs you to sign in again. Reconnect from Settings.", "auth");
        }
        finally { tokens.Release(); }
    }

    public async Task Remove(string id)
    {
        if (signingIn != null) throw new LetterException("Finish signing in first.");
        await tokens.WaitAsync();
        try
        {
            if (!profiles.Accounts.Any(a => a.Id == id)) return;
            var app = Application(profiles.ClientId);
            var account = await app.GetAccountAsync(id);
            if (account != null) await app.RemoveAsync(account);
            var next = profiles with { Accounts = profiles.Accounts.Where(a => a.Id != id).ToArray() };
            vault.Save("profiles", next);
            profiles = next;
        }
        finally { tokens.Release(); }
    }
}
