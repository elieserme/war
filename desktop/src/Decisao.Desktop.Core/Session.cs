using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Platform;

namespace Decisao.Desktop.Core;

public enum SignInResult { SignedIn, MfaRequired }

public enum ResumeResult { None, Online, Offline }

public sealed record StoreInfo(string Id, string Name);

public sealed record CompanyInfo(string TenantId, string Name);

/// <summary>
/// The session of the operator (docs/12 §1, §5.1): the sign in (with the two-step code), the company
/// and the store, kept in the local database of the company (the refresh token sealed), and the resume
/// when the app opens: online when the API answers, offline with what was kept when there is no
/// network. The screens call it; it has no window of its own, so the tests drive it.
/// </summary>
public sealed class Session : IDisposable
{
    readonly ISecretSealer sealer;
    JsonObject? auth;
    string challenge = "";
    string? dbFile;

    public AppSettings Settings { get; }
    public ApiClient Api { get; }
    public bool Online { get; private set; }

    /// <summary>What the last sync found: the PDV issues the NFC-e in contingência while offline.</summary>
    public void Reached(bool online) => Online = online;

    /// <summary>Seals what this computer keeps (the session, the certificate of the contingency).</summary>
    public ISecretSealer Sealer => sealer;
    public IReadOnlyList<StoreInfo> Stores { get; private set; } = [];

    public Session(AppSettings settings, ISecretSealer? sealer = null, HttpMessageHandler? handler = null)
    {
        Settings = settings;
        this.sealer = sealer ?? SecretSealer.ForThisSystem();
        var tokens = new Tokens();
        tokens.Changed += PersistRefresh;
        Api = new ApiClient(settings.ApiUrl, tokens, handler);
    }

    /// <summary>The file of the company of the session, or null before one is open.</summary>
    public string? DbFile => dbFile;

    /// <summary>A new context on the database of the company (the caller disposes it).</summary>
    public LocalDb OpenDb() => new(dbFile ?? throw new InvalidOperationException("Nenhuma empresa aberta."));

    void PersistRefresh()
    {
        // The refresh rotates at each use: keep the new one
        if (dbFile is null)
            return;
        using var db = OpenDb();
        var refresh = Api.Tokens.Refresh;
        if (refresh.Length == 0)
            db.DeleteMeta("refresh_token");
        else
            db.SetMeta("refresh_token", sealer.Seal(refresh, db.GetMeta("company_id")));
    }

    void OpenCompany(string companyId)
    {
        var file = Settings.DatabaseFile(companyId);
        if (file == dbFile)
            return;
        using (LocalDb.Open(file))
        {
            // Created or migrated
        }
        dbFile = file;
        using var db = OpenDb();
        db.SetMeta("company_id", companyId);
    }

    void Accept(JsonObject answer)
    {
        auth = (JsonObject)answer.DeepClone();
        auth.Remove("accessToken");
        auth.Remove("refreshToken");
        OpenCompany(Str("company.id"));
        Api.Tokens.Set(answer.Str("accessToken"), answer.Str("refreshToken"));
        using (var db = OpenDb())
            db.SetMeta("auth", auth.ToJsonString());
        LoadCachedStores();
        Settings.LastCompany = CompanyId;
        Online = true;
    }

    string Str(string path)
    {
        JsonNode? node = auth;
        foreach (var part in path.Split('.'))
            node = node?[part];
        return Json.Text(node) ?? "";
    }

    /// <summary>Email and password; MfaRequired asks for <see cref="VerifyMfaAsync"/> next.</summary>
    public async Task<SignInResult> SignInAsync(string email, string password, CancellationToken ct = default)
    {
        var answer = (JsonObject)(await Api.PostAsync("/auth/signin",
            new JsonObject { ["email"] = email.Trim(), ["password"] = password }, auth: false, ct).ConfigureAwait(false))!;
        if (answer.Bool("mfaRequired"))
        {
            challenge = answer.Str("challenge");
            return SignInResult.MfaRequired;
        }
        Accept(answer);
        return SignInResult.SignedIn;
    }

    public async Task VerifyMfaAsync(string code, CancellationToken ct = default)
    {
        var answer = await Api.PostAsync("/auth/mfa/verify",
            new JsonObject { ["challenge"] = challenge, ["code"] = code.Trim() }, auth: false, ct).ConfigureAwait(false);
        Accept((JsonObject)answer!);
        challenge = "";
    }

    /// <summary>The companies of the user.</summary>
    public IReadOnlyList<CompanyInfo> Companies =>
        auth.Array("companies")?.Select(c => new CompanyInfo(c.Str("tenantId"), c.Str("tradeName"))).ToArray() ?? [];

    public async Task RefreshCompaniesAsync(CancellationToken ct = default)
    {
        var id = CompanyId;
        var me = await Api.GetAsync("/auth/me", ct).ConfigureAwait(false);
        if (auth is null || id != CompanyId || me?["company"]?["id"]?.GetValue<string>() != id) return;
        auth["company"] = me["company"]?.DeepClone();
        auth["companies"] = me["companies"]?.DeepClone();
        using var db = OpenDb();
        db.SetMeta("auth", auth.ToJsonString());
    }

    public async Task SwitchCompanyAsync(string tenantId, CancellationToken ct = default)
    {
        if (tenantId == CompanyId)
            return;
        var answer = await Api.PostAsync("/auth/switch-tenant", new JsonObject { ["tenantId"] = tenantId }, ct: ct).ConfigureAwait(false);
        Accept((JsonObject)answer!);
    }

    /// <summary>The stores the user may sell in (asked to the API and kept).</summary>
    public async Task<IReadOnlyList<StoreInfo>> LoadStoresAsync(CancellationToken ct = default)
    {
        var me = await Api.GetAsync("/auth/me", ct).ConfigureAwait(false);
        var list = await Api.GetAsync("/stores?page=0&size=100&sort=name", ct).ConfigureAwait(false) as JsonArray ?? [];
        // Empty or missing grants must never expose a cached store.
        var allowed = me.Array("stores")?.Select(s => Json.Text(s)).ToHashSet() ?? [];
        var kept = new JsonArray();
        foreach (var store in list)
            if (allowed.Contains(store.Str("id")) && store.Bool("active", true))
                kept.Add(new JsonObject { ["id"] = store.Str("id"), ["name"] = store.Str("name") });
        auth!["stores"] = me?["stores"]?.DeepClone();
        using (var db = OpenDb())
        {
            db.SetMeta("auth", auth.ToJsonString());
            db.SetMeta("stores:" + UserId, kept.ToJsonString());
        }
        LoadCachedStores();
        return Stores;
    }

    void LoadCachedStores()
    {
        using var db = OpenDb();
        var allowed = auth.Array("stores")?.Select(s => Json.Text(s)).ToHashSet() ?? [];
        Stores = (JsonNode.Parse(db.GetMeta("stores:" + UserId, "[]")) as JsonArray ?? [])
            .Where(s => allowed.Contains(s.Str("id")))
            .Select(s => new StoreInfo(s.Str("id"), s.Str("name"))).ToArray();
        var selected = db.GetMeta("store_id:" + UserId);
        StoreId = Stores.Any(s => s.Id == selected) ? selected : "";
    }

    public void SelectStore(string storeId)
    {
        if (Stores.All(s => s.Id != storeId))
            throw new InvalidOperationException("Essa loja não é sua.");
        using var db = OpenDb();
        db.SetMeta("store_id:" + UserId, storeId);
        StoreId = storeId;
    }

    /// <summary>At start: the last session, online if the API takes it, offline if there is no network.</summary>
    public async Task<ResumeResult> ResumeAsync(CancellationToken ct = default)
    {
        var company = Settings.LastCompany;
        if (company.Length == 0)
            return ResumeResult.None;
        OpenCompany(company);
        string sealedRefresh, kept;
        using (var db = OpenDb())
        {
            sealedRefresh = db.GetMeta("refresh_token");
            kept = db.GetMeta("auth");
        }
        if (sealedRefresh.Length == 0 || kept.Length == 0)
            return ResumeResult.None;
        string refresh;
        try
        {
            refresh = sealer.Unseal(sealedRefresh);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            // Sealed by another user (or system): sign in again
            return ResumeResult.None;
        }
        auth = Json.Parse(kept);
        LoadCachedStores();
        Api.Tokens.Set("", refresh);
        try
        {
            var me = await Api.GetAsync("/auth/me", ct).ConfigureAwait(false);
            // The permissions and the name may have changed since the last session
            auth["stores"] = me?["stores"]?.DeepClone();
            auth["permissions"] = me?["permissions"]?.DeepClone();
            auth["user"] = me?["user"]?.DeepClone();
            using (var db = OpenDb())
                db.SetMeta("auth", auth.ToJsonString());
            LoadCachedStores();
            Online = true;
            return ResumeResult.Online;
        }
        catch (NetworkException)
        {
            Online = false;
            return ResumeResult.Offline;
        }
        catch (ApiException)
        {
            // The refresh was refused (signed out elsewhere, password changed)
            auth = null;
            return ResumeResult.None;
        }
    }

    public async Task SignOutAsync()
    {
        var refresh = Api.Tokens.Refresh;
        if (refresh.Length > 0)
        {
            try
            {
                await Api.PostAsync("/auth/signout", new JsonObject { ["refreshToken"] = refresh }).ConfigureAwait(false);
            }
            catch (Exception e) when (e is NetworkException or ApiException)
            {
                // Offline or already over: the local session ends anyway
            }
        }
        Api.Tokens.Clear();
        auth = null;
    }

    public bool Can(string permission) =>
        auth.Array("permissions")?.Any(p => Json.Text(p) is "*" || Json.Text(p) == permission) ?? false;

    public bool SignedIn => auth is not null;
    public string UserName => Str("user.name");
    public string UserId => Str("user.id");
    public string CompanyId => Str("company.id");
    public string CompanyName => Str("company.tradeName");
    public string StoreId { get; private set; } = "";
    public string StoreName => Stores.FirstOrDefault(s => s.Id == StoreId)?.Name ?? "";

    /// <summary>The CNPJ of the company, as the API has it.</summary>
    public string CompanyCnpj => Str("company.cnpj");

    /// <summary>The CNPJ (or CPF) of the company, formatted.</summary>
    public string CompanyDocument
    {
        get
        {
            var d = Str("company.cnpj");
            return d.Length switch
            {
                14 => $"CNPJ {d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}",
                11 => $"CPF {d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}",
                _ => d,
            };
        }
    }

    public void Dispose() => Api.Dispose();
}
