namespace Letter;

internal interface IAccounts
{
    Profiles Profiles { get; }
    string Alias(Account a);
    Task<string> Access(string id, CancellationToken ct);
    Task<Account> Connect(string expectation, CancellationToken ct);
    Task Disconnect(string id, CancellationToken ct);
    void Cancel();
}
internal sealed class MicrosoftAccounts : IAccounts
{
    // Public Microsoft Entra application ID for Letter.
    internal const string DefaultClientId = "235a9715-d127-4a2d-baaa-dec591fae16a";
    readonly Identity identity;
    readonly HttpClient http;
    public Profiles Profiles => identity.Profiles;
    public string Alias(Account a) => string.IsNullOrWhiteSpace(a.Name) ? a.Address : a.Name;
    public MicrosoftAccounts(Vault profile, HttpClient http)
    {
        this.http = http;
        identity = new Identity(profile, DefaultClientId);
    }
    // Keep interactive and silent sign-in from racing a cache write.
    readonly SemaphoreSlim access = new(1, 1);
    public async Task<string> Access(string id, CancellationToken ct)
    {
        await access.WaitAsync(ct);
        try { return await identity.Access(id, ct); } finally { access.Release(); }
    }
    public async Task<Account> Connect(string expectation, CancellationToken ct)
    {
        await access.WaitAsync(ct);
        try { return await identity.Connect(expectation, token => new GraphMailbox(http, token, ct).Profile(), ct); }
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
    // This is the stable location of the encrypted Windows profile.
    internal static Vault Profile => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LetterHybrid"));
    internal static HttpClient MailHttp(HttpMessageHandler? transport = null) => new(transport ?? new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    { MaxResponseContentBufferSize = 40 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(45) };
}
