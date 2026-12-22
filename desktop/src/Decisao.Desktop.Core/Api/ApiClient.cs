using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Decisao.Desktop.Core.Api;

/// <summary>A problem+json of the API (02 §8.2).</summary>
public sealed class ApiException : Exception
{
    public int Status { get; }
    public string Code { get; }
    public string RequestId { get; }
    /// <summary>(field, message), from "errors" (only in a validation error).</summary>
    public IReadOnlyList<(string Field, string Message)> Fields { get; }

    ApiException(int status, string code, string requestId, string detail, List<(string, string)> fields) : base(detail)
    {
        Status = status;
        Code = code;
        RequestId = requestId;
        Fields = fields;
    }

    public static ApiException FromProblem(int status, string body)
    {
        string code = "", requestId = "", detail = "";
        var fields = new List<(string, string)>();
        try
        {
            if (JsonNode.Parse(body) is JsonObject problem)
            {
                code = problem.Str("code");
                requestId = problem.Str("requestId");
                detail = problem.Str("detail");
                if (detail.Length == 0)
                    detail = problem.Str("title");
                if (problem["errors"] is JsonObject errors)
                    foreach (var (field, messages) in errors)
                        if (messages is JsonArray list)
                            foreach (var message in list)
                                fields.Add((field, Json.Text(message) ?? ""));
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Not a problem+json (a proxy, an HTML page): the status says enough
        }
        if (detail.Length == 0)
            detail = $"A API respondeu {status}.";
        return new ApiException(status, code, requestId, detail, fields);
    }

    /// <summary>The message and the messages of the fields, one per line.</summary>
    public string FullMessage => Fields.Count == 0
        ? Message
        : Message + Environment.NewLine + string.Join(Environment.NewLine, Fields.Select(f => f.Message));
}

/// <summary>No answer: no network, the server down, a timeout or a certificate refused. The app treats it as "offline".</summary>
public sealed class NetworkException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The tokens of the session, shared by the screens and the sync.</summary>
public sealed class Tokens
{
    readonly Lock gate = new();
    internal SemaphoreSlim RefreshGate { get; } = new(1, 1);
    string access = "", refresh = "";

    public string Access { get { lock (gate) return access; } }
    public string Refresh { get { lock (gate) return refresh; } }

    /// <summary>Raised (on the thread that refreshed) when the tokens change: the session keeps the refresh token.</summary>
    public event Action? Changed;

    public void Set(string newAccess, string newRefresh)
    {
        lock (gate)
        {
            access = newAccess;
            refresh = newRefresh;
        }
        Changed?.Invoke();
    }

    public void Clear() => Set("", "");
}

/// <summary>
/// The client of the API (docs/12 §1, 02 §8): JSON in and out, the access token as Bearer, and on a
/// 401 of an expired token one refresh (shared: the first caller refreshes, the others wait and use
/// the new token) and the request again. A failure of the API is an <see cref="ApiException"/>; no
/// connection is a <see cref="NetworkException"/>.
/// </summary>
public sealed class ApiClient : IDisposable
{
    public const string UserAgent = "decisao-desktop/2";
    readonly HttpClient http;
    readonly HttpClient stream;

    public string BaseUrl { get; set; }
    public Tokens Tokens { get; }

    /// <summary>The X-Total-Count of the last list (-1 without one).</summary>
    public long LastTotal { get; private set; } = -1;

    /// <summary>The refresh was refused: the session is over and the operator must sign in again.</summary>
    public event Action? SessionEnded;

    /// <summary>Creates the request and event-stream clients for one API endpoint and session.</summary>
    /// <param name="baseUrl">API root including the version prefix. A trailing slash is optional.</param>
    /// <param name="tokens">Shared session credentials updated when the client refreshes access.</param>
    /// <param name="handler">The tests pass a fake API; null is the network.</param>
    public ApiClient(string baseUrl, Tokens tokens, HttpMessageHandler? handler = null)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        Tokens = tokens;
        handler ??= new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
        };
        http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        // The stream of the events stays open: no timeout of the client, only the silence (EventsStream)
        stream = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        foreach (var client in new[] { http, stream })
            client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    /// <summary>The client of the stream of the events (no timeout).</summary>
    internal HttpClient StreamClient => stream;

    async Task<(int Status, string Body, HttpResponseHeaders? Headers)> SendAsync(HttpMethod method, string path, string? body,
        string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.Accept.ParseAdd("application/json");
        if (token.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ((int)response.StatusCode, text, response.Headers);
        }
        catch (HttpRequestException e)
        {
            throw new NetworkException($"Sem conexão com a API ({e.Message}).", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new NetworkException("A API não respondeu a tempo.", e);
        }
    }

    async Task<bool> TryRefreshAsync(string usedToken, CancellationToken ct)
    {
        await Tokens.RefreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Another caller refreshed while this one waited: its token is the new one
            if (Tokens.Access.Length > 0 && Tokens.Access != usedToken)
                return true;
            if (Tokens.Refresh.Length == 0)
                return false;
            var body = new JsonObject { ["refreshToken"] = Tokens.Refresh }.ToJsonString();
            var (status, text, _) = await SendAsync(HttpMethod.Post, "/auth/refresh", body, "", ct).ConfigureAwait(false);
            if (status != 200)
            {
                // Refused (revoked, expired, the password changed): the session is over. A 5xx is not.
                if (status is >= 400 and < 500)
                {
                    Tokens.Clear();
                    SessionEnded?.Invoke();
                }
                return false;
            }
            var answer = Json.Parse(text);
            Tokens.Set(answer.Str("accessToken"), answer.Str("refreshToken"));
            return true;
        }
        finally
        {
            Tokens.RefreshGate.Release();
        }
    }

    /// <summary>The answer (null for 204). Path is after the base (/auth/me).</summary>
    public async Task<JsonNode?> CallAsync(HttpMethod method, string path, JsonNode? body = null, bool auth = true,
        CancellationToken ct = default)
    {
        var payload = body?.ToJsonString();
        var token = "";
        if (auth)
        {
            if (Tokens.Access.Length == 0 && !await TryRefreshAsync("", ct).ConfigureAwait(false))
                throw ApiException.FromProblem(401, """{"code":"unauthorized","detail":"A sessão terminou: entre de novo."}""");
            token = Tokens.Access;
        }
        var (status, text, headers) = await SendAsync(method, path, payload, token, ct).ConfigureAwait(false);
        if (auth && status == 401)
        {
            var problem = ApiException.FromProblem(status, text);
            if (problem.Code is "token_expired" or "token_invalid" or "unauthorized" &&
                await TryRefreshAsync(token, ct).ConfigureAwait(false))
                (status, text, headers) = await SendAsync(method, path, payload, Tokens.Access, ct).ConfigureAwait(false);
        }
        if (status is < 200 or >= 300)
            throw ApiException.FromProblem(status, text);
        LastTotal = headers is not null && headers.TryGetValues("X-Total-Count", out var values) &&
            long.TryParse(values.FirstOrDefault()?.Trim(), out var total) ? total : -1;
        return status == 204 || string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    public Task<JsonNode?> GetAsync(string path, CancellationToken ct = default) => CallAsync(HttpMethod.Get, path, null, true, ct);

    public Task<JsonNode?> PostAsync(string path, JsonNode? body, bool auth = true, CancellationToken ct = default) =>
        CallAsync(HttpMethod.Post, path, body, auth, ct);

    /// <summary>A new access token after <paramref name="usedToken"/> was refused (the stream of the events):
    /// false when the session is over or the API did not answer.</summary>
    public async Task<bool> RefreshAfterAsync(string usedToken, CancellationToken ct = default)
    {
        try
        {
            return await TryRefreshAsync(usedToken, ct).ConfigureAwait(false);
        }
        catch (NetworkException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        http.Dispose();
        stream.Dispose();
    }
}
