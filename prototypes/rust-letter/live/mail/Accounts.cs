using System.Text.Json;
using Microsoft.Identity.Client;

namespace Letter;

internal interface IAccounts
{
    Profiles Profiles { get; }
    string Alias(Account a);
    string Preferred { get; }
    Task<string> Access(string id, CancellationToken ct);
    Task<Account> Connect(string clientId, string expectation, CancellationToken ct);
    Task Disconnect(string id, CancellationToken ct);
    void Cancel();
}
internal sealed class MicrosoftAccounts : IAccounts
{
    // Public Microsoft Entra application ID for Letter.
    internal const string DefaultClientId = "235a9715-d127-4a2d-baaa-dec591fae16a";
    readonly Identity identity;
    readonly HttpClient http;
    readonly Dictionary<string, string> names = new();
    public Profiles Profiles => identity.Profiles;
    public string Preferred { get; } = "";
    public string Alias(Account a) => names.GetValueOrDefault(a.Id,
        !string.IsNullOrWhiteSpace(a.Name) ? a.Name : a.Address);
    public MicrosoftAccounts(Vault personal, Vault original, HttpClient http)
    {
        this.http = http;
        Bootstrap(personal, original);
        identity = new Identity(personal, DefaultClientId);
        try
        {
            var settings = original.Load<JsonElement?>("settings");
            if (settings is not JsonElement s || s.ValueKind != JsonValueKind.Object) return;
            if (s.TryGetProperty("last", out var last) && last.ValueKind == JsonValueKind.Object &&
               last.TryGetProperty("account", out var chosen)) Preferred = chosen.GetString() ?? "";
            if (!s.TryGetProperty("accounts", out var options)) return;
            foreach (var a in Profiles.Accounts)
                if (options.ValueKind == JsonValueKind.Object && (options.TryGetProperty("id:" + a.Id, out var profile) || options.TryGetProperty(a.Id, out profile))
                   && profile.ValueKind == JsonValueKind.Object && profile.TryGetProperty("alias", out var field)
                   && field.GetString() is string title && !string.IsNullOrWhiteSpace(title))
                    names[a.Id] = title;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or System.Security.Cryptography.CryptographicException) { }
    }
    // Only bootstrap an empty user profile. Copy the existing opaque DPAPI
    // cache for this registration, still sealed for the signed-in Windows
    // user. MSAL handles account selection, token renewal and persistence.
    // Profiles become visible only after the independent cache is in place.
    internal static void Bootstrap(Vault personal, Vault source)
    {
        if (File.Exists(Path.Combine(personal.Root, "profiles.bin"))) return;
        var accounts = source.Load<Profiles>("profiles");
        if (accounts == null || !Guid.TryParse(accounts.ClientId, out var app) || app == Guid.Empty) return;
        Directory.CreateDirectory(personal.Root);
        string name = "msal-" + app.ToString("N") + ".bin";
        var path = Path.Combine(source.Root, name);
        if (accounts.Accounts.Length > 0 && File.Exists(path))
        {
            var target = Path.Combine(personal.Root, name);
            string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(path, temp, false);
                File.Move(temp, target, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        personal.Save("profiles", accounts);
    }
    // Serialize silent access with interactive sign-in so two sessions
    // cannot race a token-cache write within the hybrid.
    readonly SemaphoreSlim access = new(1, 1);
    public async Task<string> Access(string id, CancellationToken ct)
    {
        await access.WaitAsync(ct);
        try { return await identity.Access(id, ct); } finally { access.Release(); }
    }
    public async Task<Account> Connect(string clientId, string expectation, CancellationToken ct)
    {
        var app = Profiles.ClientId;
        if (!string.IsNullOrWhiteSpace(app)) clientId = app;
        await access.WaitAsync(ct);
        try { return await identity.Connect(clientId, expectation, token => new GraphMailbox(http, token, ct).Profile(), ct); }
        finally { access.Release(); }
    }
    public async Task Disconnect(string id, CancellationToken ct)
    {
        await access.WaitAsync(ct);
        try { await identity.Remove(id); } finally { access.Release(); }
    }
    public void Cancel() => identity.Cancel();
}
internal static class Local
{
    internal static Vault Hybrid => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LetterHybrid"));
    internal static Vault Original => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LetterMail"));
    internal static HttpClient MailHttp(HttpMessageHandler? transport = null) => new(transport ?? new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    { MaxResponseContentBufferSize = 40 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(45) };
}
