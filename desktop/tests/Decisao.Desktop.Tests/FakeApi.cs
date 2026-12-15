using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Platform;
using Microsoft.Data.Sqlite;

namespace Decisao.Desktop.Tests;

/// <summary>
/// A fake API in the process (an HttpMessageHandler): each route answers what the test set, and the
/// requests are kept. The stream of the events is a channel the test writes lines to.
/// </summary>
public sealed class FakeApi : HttpMessageHandler
{
    public delegate (int Status, string Body) Route(HttpRequestMessage request, string body);

    readonly ConcurrentDictionary<string, Route> routes = new();
    public ConcurrentQueue<(string Method, string Path, string Body, string Auth)> Requests { get; } = new();
    public Channel<string>? Events { get; private set; }
    public int EventsStatus { get; set; } = 200;
    public bool Offline { get; set; }

    /// <summary>"GET /auth/me" → the answer; the path without the query string. A segment "*" takes any one
    /// ("POST /sales-orders/*/nfce"), when no route is exact.</summary>
    public void On(string route, Route answer) => routes[route] = answer;

    public void On(string route, int status, string body) => routes[route] = (_, _) => (status, body);

    public void On(string route, JsonNode body) => On(route, 200, body.ToJsonString());

    public IEnumerable<(string Method, string Path, string Body, string Auth)> Posts(string path) =>
        Requests.Where(r => r.Method == "POST" && r.Path == path);

    /// <summary>Opens the stream of the events: what the test writes goes to the app.</summary>
    public Channel<string> OpenEvents()
    {
        Events = Channel.CreateUnbounded<string>();
        return Events;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Offline)
            throw new HttpRequestException("Sem rede (teste).");
        var path = request.RequestUri!.AbsolutePath;
        var cut = path.IndexOf("/v1", StringComparison.Ordinal);
        if (cut >= 0)
            path = path[(cut + 3)..];
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Enqueue((request.Method.Method, path, body, request.Headers.Authorization?.Parameter ?? ""));
        if (path == "/sync/events" && Events is { } events)
        {
            if (EventsStatus != 200)
                return new HttpResponseMessage((HttpStatusCode)EventsStatus) { Content = new StringContent("{}") };
            var stream = new EventStream(events.Reader, ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        }
        if (!routes.TryGetValue($"{request.Method.Method} {path}", out var route) &&
            (route = routes.FirstOrDefault(r => Matches(r.Key, $"{request.Method.Method} {path}")).Value) is null)
            return Problem(404, "not_found", $"Sem rota: {request.Method.Method} {path}");
        var (status, text) = route(request, body);
        return new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(text, Encoding.UTF8, status >= 400 ? "application/problem+json" : "application/json"),
        };
    }

    static bool Matches(string pattern, string route)
    {
        if (!pattern.Contains('*'))
            return false;
        var (p, r) = (pattern.Split('/'), route.Split('/'));
        return p.Length == r.Length && p.Zip(r).All(x => x.First == "*" || x.First == x.Second);
    }

    public static HttpResponseMessage Problem(int status, string code, string detail) => new((HttpStatusCode)status)
    {
        Content = new StringContent(new JsonObject { ["code"] = code, ["detail"] = detail }.ToJsonString()),
    };

    public static string ProblemBody(string code, string detail, JsonObject? errors = null) =>
        new JsonObject { ["code"] = code, ["detail"] = detail, ["errors"] = errors }.ToJsonString();

    /// <summary>The body of the stream: the lines the test writes, as they come.</summary>
    sealed class EventStream(ChannelReader<string> reader, CancellationToken requestCt) : Stream
    {
        byte[] pending = [];
        int offset;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (offset >= pending.Length)
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, requestCt);
                try
                {
                    var line = await reader.ReadAsync(both.Token);
                    pending = Encoding.UTF8.GetBytes(line + "\n");
                    offset = 0;
                }
                catch (ChannelClosedException)
                {
                    return 0;
                }
            }
            var n = Math.Min(buffer.Length, pending.Length - offset);
            pending.AsMemory(offset, n).CopyTo(buffer);
            offset += n;
            return n;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>A folder of its own for a test, deleted at the end.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "decisao-tests-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        // The pool keeps the files open on Windows
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>A sealer that only marks the text (the tests do not touch DPAPI nor the keyring).</summary>
public sealed class PlainSealer : ISecretSealer
{
    public string Seal(string secret, string slot) => "plain:" + secret;

    public string Unseal(string sealedText) =>
        sealedText.StartsWith("plain:", StringComparison.Ordinal)
            ? sealedText[6..]
            : throw new System.Security.Cryptography.CryptographicException("outro");
}

public static class Fixtures
{
    /// <summary>A database with a store, products, customers, methods and an open cash session (the ones of the Lazarus tests).</summary>
    public static LocalDb SaleDb(TempDir dir) => FillSale(LocalDb.Open(dir.File("sale.db")));

    public static LocalDb FillSale(LocalDb db)
    {
        var writer = new Core.Sync.MirrorWriter(db);
        void Put(string entity, string json) => writer.Upsert(entity, Core.Json.Parse(json));
        Put("store", """{"id":"s1","name":"Loja Centro"}""");
        Put("warehouse", """{"id":"w1","storeId":"s1","code":"01","name":"Loja","isDefault":true,"active":true}""");
        Put("warehouse", """{"id":"w2","storeId":"s2","code":"02","name":"Outra","isDefault":true,"active":true}""");
        Put("category", """{"id":"c1","name":"Mercearia","active":true}""");
        Put("category", """{"id":"c2","name":"Frios","active":true}""");
        Put("product", """{"id":"p1","kind":"product","sku":"CAFE-1","barcode":"7891000100103","name":"Café 500 g","salePrice":"18.90","promoPrice":null,"controlsStock":true,"allowFraction":false,"active":true,"categoryId":"c1"}""");
        Put("product", """{"id":"p2","kind":"product","sku":"QUEIJO","barcode":null,"name":"Queijo minas (kg)","salePrice":"49.90","controlsStock":true,"allowFraction":true,"active":true,"categoryId":"c2"}""");
        Put("product", """{"id":"p3","kind":"service","sku":"ENTREGA","name":"Entrega","salePrice":"10.00","active":true}""");
        Put("product", """{"id":"p4","kind":"product","sku":"VELHO","name":"Café antigo","salePrice":"1.00","active":false}""");
        Put("stock_balance", """{"id":"b1","productId":"p1","warehouseId":"w1","storeId":"s1","quantity":"10.0000","available":"8.0000","reserved":"2.0000"}""");
        Put("stock_balance", """{"id":"b2","productId":"p1","warehouseId":"w2","storeId":"s2","quantity":"50.0000","available":"50.0000"}""");
        Put("partner", """{"id":"c1","name":"Maria Souza","document":"12345678909","active":true}""");
        Put("partner", """{"id":"c2","name":"José Lima","document":"98765432100","active":true}""");
        Put("payment_method", """{"id":"m1","name":"Dinheiro","kind":"cash","allowsChange":true,"maxInstallments":1,"availableInPos":true,"active":true,"sortOrder":1}""");
        Put("payment_method", """{"id":"m2","name":"Crédito","kind":"credit_card","allowsChange":false,"maxInstallments":6,"availableInPos":true,"active":true,"sortOrder":2}""");
        Put("payment_method", """{"id":"m3","name":"Boleto","kind":"bank_slip","allowsChange":false,"maxInstallments":1,"availableInPos":false,"active":true,"sortOrder":3}""");
        Put("cash_session", """{"id":"k1","storeId":"s1","operatorId":"u1","status":"open","openedAt":"2026-11-24T08:00:00Z"}""");
        return db;
    }
}
