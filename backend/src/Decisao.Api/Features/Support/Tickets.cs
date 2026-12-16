using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Decisao.Api.Features.Support;

// The support tickets (04 §15): a user of a company opens one, and the support team (the
// operators of the platform) answers it in the admin. A ticket belongs to its company and to a
// user of it, who sees it with the users of support.manage (admin and owner); its messages are
// the company's side or the support's, with up to 5 files each (images or PDF) in S3.
//
//   waiting_support ──(the support replies)──▶ waiting_user ──(the company replies)──▶ waiting_support
//           any ──(an operator closes)──▶ closed ──(a reply within 7 days, or the support's)──▶ reopened
//
// The support team hears of a ticket opened or answered by e-mail (SUPPORT_EMAIL), and the user
// of an answer, of a ticket opened for them and of its close.

public sealed record TicketUser(Guid Id, string? Name, string? Email);

public sealed record AttachmentView(Guid Id, string FileName, string ContentType, int Size, string Url);

public sealed record MessageView(Guid Id, string Author, string AuthorName, string Body, DateTime CreatedAt,
    IReadOnlyList<AttachmentView> Attachments);

/// <summary>A ticket; with its messages (the oldest first) when it is read alone</summary>
public sealed record TicketView(Guid Id, long Number, string CompanyId, string CompanyName, TicketUser? User, string Subject,
    string Category, string Status, string OpenedBy, DateTime LastMessageAt, string? LastAuthor, long MessageCount, DateTime CreatedAt,
    DateTime? ClosedAt, DateTime? ReopenUntil,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MessageView>? Messages = null);

/// <summary>A file of a message as it was sent</summary>
public sealed record SentFile(string Name, byte[] Data);

/// <summary>A file written to S3, to insert with its message</summary>
public sealed record StoredFile(Guid Id, string Name, string ContentType, string Key, int Size);

/// <summary>
/// What opens a ticket or answers it: the subject and the category open it (and, by an operator,
/// the company and its user), the body and the files answer
/// </summary>
public sealed class TicketMessage
{
    public string CompanyId { get; set; } = "";
    public Guid? UserId { get; set; }
    public string Subject { get; set; } = "";
    public string Category { get; set; } = "";
    public string Body { get; set; } = "";
    public List<SentFile> Files { get; } = [];

    public sealed class Json
    {
        public string? CompanyId { get; init; }
        public Guid? UserId { get; init; }
        public string? Subject { get; init; }
        public string? Category { get; init; }
        public string? Body { get; init; }
    }

    /// <summary>
    /// Reads a message as JSON, or as multipart/form-data with its files in the part "files" (one
    /// part per file) and the other fields as text parts
    /// </summary>
    public static async Task<TicketMessage> Read(HttpRequest request, CancellationToken ct)
    {
        var message = new TicketMessage();
        if (!(request.ContentType ?? "").StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            string text;
            using (var reader = new StreamReader(request.Body, Encoding.UTF8))
            {
                text = (await reader.ReadToEndAsync(ct)).Trim();
            }
            if (text.Length == 0 || text == "null")
            {
                throw Problem.Invalid("request", "não deve ser nulo").ToException();
            }
            var kind = request.ContentType?.ToLowerInvariant() ?? "";
            if (kind.Length > 0 && !kind.StartsWith("application/json", StringComparison.Ordinal) && !kind.Contains("+json", StringComparison.Ordinal))
            {
                throw Problem.UnsupportedMediaType().ToException();
            }
            try
            {
                var r = JsonConventions.Deserialize<Json>(text)!;
                message.CompanyId = (r.CompanyId ?? "").Trim().ToUpperInvariant();
                message.UserId = r.UserId;
                (message.Subject, message.Category, message.Body) = (r.Subject ?? "", r.Category ?? "", r.Body ?? "");
            }
            catch (JsonException e)
            {
                throw JsonBodyErrors.Of(e, typeof(Json)).ToException();
            }
            return message;
        }
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 } boundary)
        {
            throw Problem.UnsupportedMediaType().ToException();
        }
        var parts = new MultipartReader(boundary, request.Body);
        try
        {
            while (await parts.ReadNextSectionAsync(ct) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition))
                {
                    continue;
                }
                using var buffer = new MemoryStream();
                await section.Body.CopyToAsync(buffer, ct);
                var data = buffer.ToArray();
                string Text() => Encoding.UTF8.GetString(data);
                switch (HeaderUtilities.RemoveQuotes(disposition.Name).Value ?? "")
                {
                    case "files" or "file":
                        message.Files.Add(new SentFile(HeaderUtilities.RemoveQuotes(disposition.FileNameStar).Value
                            ?? HeaderUtilities.RemoveQuotes(disposition.FileName).Value ?? "", data));
                        break;
                    case "companyId":
                        message.CompanyId = Text().Trim().ToUpperInvariant();
                        break;
                    case "userId":
                        if (Guid.TryParse(Text().Trim(), out var id))
                        {
                            message.UserId = id;
                        }
                        else if (Text().Trim().Length > 0)
                        {
                            throw Problem.Invalid("userId", "deve ser um UUID").ToException();
                        }
                        break;
                    case "subject":
                        message.Subject = Text();
                        break;
                    case "category":
                        message.Category = Text();
                        break;
                    case "body":
                        message.Body = Text();
                        break;
                }
            }
        }
        catch (InvalidDataException e)
        {
            throw Problem.BadRequest(e.Message).ToException();
        }
        return message;
    }

    /// <summary>Validates the message; opening, the subject and the category too</summary>
    public void Check(bool opening)
    {
        var errors = new Dictionary<string, List<string>>();
        void Text(string field, string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                errors[field] = ["não deve estar em branco"];
            }
            else if (value.EnumerateRunes().Count() > max)
            {
                errors[field] = [$"tamanho deve ser entre 0 e {max}"];
            }
        }
        if (opening)
        {
            Text("subject", Subject, Tickets.MaxSubject);
            if (!Tickets.Categories.ContainsKey(Category))
            {
                errors["category"] = ["deve ser question, problem, billing ou suggestion"];
            }
        }
        Text("body", Body, Tickets.MaxBody);
        if (Files.Count > Tickets.MaxFiles)
        {
            errors["files"] = [$"envie no máximo {Tickets.MaxFiles} arquivos"];
        }
        if (errors.Count > 0)
        {
            throw Problem.Validation(errors).ToException();
        }
    }
}

public sealed partial class Tickets(AppDbContext db, IObjectStorage storage, ImageUrls urls, AppSettings settings, ILogger<Tickets> log)
{
    /// <summary>Sees and answers every ticket of the company</summary>
    public const string Manage = "support.manage";

    /// <summary>How long a reply of the company reopens a closed ticket</summary>
    public const int ReopenDays = 7;

    public const int MaxSubject = 200;
    public const int MaxBody = 10_000;
    public const int MaxFiles = 5;
    private const int ExcerptSize = 600;

    /// <summary>A message takes up to 5 files of 10 MB in all: under MAX_BODY_BYTES (11 MB) with the envelope</summary>
    private const int MaxFilesBytes = 10 << 20;

    /// <summary>The categories of a ticket and their labels (the e-mails)</summary>
    public static readonly IReadOnlyDictionary<string, string> Categories = new Dictionary<string, string>
    {
        ["question"] = "Dúvida", ["problem"] = "Problema", ["billing"] = "Cobrança", ["suggestion"] = "Sugestão",
    };

    /// <summary>The pattern of a search: the text with its % and _ escaped, between %</summary>
    public static string Like(string text) =>
        "%" + text.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";

    private sealed class Row
    {
        public SupportTicket Ticket { get; init; } = null!;
        public string Company { get; init; } = "";
        public string? LegalName { get; init; }
        public string? UserName { get; init; }
        public string? UserEmail { get; init; }
        public long Messages { get; init; }
        public string? LastAuthor { get; init; }
    }

    /// <summary>The where of the tickets (t, with their company c); status is one, or open (any but closed)</summary>
    private static SqlText Where(string status) =>
        new SqlText("true").Append($" and ({status} = '' or t.status = {status} or ({status} = 'open' and t.status <> 'closed'))");

    private const string From = " from support_ticket t join company c on c.id = t.company_id where ";

    /// <summary>The tickets of the where (and what follows it) with what their views show</summary>
    private Task<List<Row>> Rows(SqlText where, string tail, CancellationToken ct)
    {
        var map = Table<SupportTicket>.Map;
        var text = new SqlText("""
            select c.trade_name, c.legal_name, u.name, u.email,
            (select count(*) from support_message m where m.ticket_id = t.id),
            (select m.author from support_message m where m.ticket_id = t.id order by m.created_at desc, m.id desc limit 1),
            """ + " " + map.Select("t") + " from support_ticket t join company c on c.id = t.company_id"
            + " left join custom_user u on u.id = t.user_id where ").Also(x => Common.Crud.Crud.Append(x, where)).Push(tail);
        return db.Sql.Rows(text, r => new Row
        {
            Company = r.GetString(0), LegalName = r.IsDBNull(1) ? null : r.GetString(1), UserName = r.IsDBNull(2) ? null : r.GetString(2),
            UserEmail = r.IsDBNull(3) ? null : r.GetString(3), Messages = r.GetInt64(4), LastAuthor = r.IsDBNull(5) ? null : r.GetString(5),
            Ticket = map.Read(r, 6),
        }, ct);
    }

    private static TicketView View(Row r, IReadOnlyList<MessageView>? messages = null)
    {
        var t = r.Ticket;
        return new TicketView(t.Id, t.Number, t.CompanyId, r.Company, t.UserId is { } user ? new TicketUser(user, r.UserName, r.UserEmail) : null,
            t.Subject, t.Category, t.Status, t.OpenedBy, t.LastMessageAt, r.LastAuthor, r.Messages, t.CreatedAt, t.ClosedAt,
            t.ClosedAt?.AddDays(ReopenDays), messages);
    }

    /// <summary>
    /// A page of the tickets of the company (the caller's own, or all), the latest activity first;
    /// q is the subject or the number
    /// </summary>
    public Task<(List<TicketView> Items, long Total)> OfCompany(string company, Guid? user, string status, string q, int page, int size,
        CancellationToken ct)
    {
        var where = Where(status).Append($" and t.company_id = {company}");
        if (user is { } u)
        {
            where.Append($" and t.user_id = {u}");
        }
        if (q.Length > 0)
        {
            where.Append($" and (t.subject ilike {Like(q)} escape '\\' or t.number::text = {q})");
        }
        return Page(where, page, size, ct);
    }

    /// <summary>A page of the tickets of every company; q is the subject, the name or the CNPJ of the company, or the number</summary>
    public Task<(List<TicketView> Items, long Total)> OfPlatform(string status, string company, string category, string q, int page,
        int size, CancellationToken ct)
    {
        var (upperCompany, upper) = (company.ToUpperInvariant(), q.ToUpperInvariant());
        var where = Where(status);
        if (company.Length > 0)
        {
            where.Append($" and t.company_id = {upperCompany}");
        }
        if (category.Length > 0)
        {
            where.Append($" and t.category = {category}");
        }
        if (q.Length > 0)
        {
            var p = where.Param(Like(q));
            where.Push(" and (t.subject ilike " + p + @" escape '\' or c.trade_name ilike " + p + @" escape '\' or c.legal_name ilike "
                + p + @" escape '\'").Append($" or t.company_id = {upper} or t.number::text = {q})");
        }
        return Page(where, page, size, ct);
    }

    private async Task<(List<TicketView> Items, long Total)> Page(SqlText where, int page, int size, CancellationToken ct)
    {
        var total = await db.Sql.Scalar<long>(new SqlText("select count(*)" + From).Also(x => Common.Crud.Crud.Append(x, where)), ct);
        var rows = await Rows(where, $" order by t.last_message_at desc, t.number desc limit {size} offset {page * size}", ct);
        return (rows.Select(r => View(r)).ToList(), total);
    }

    /// <summary>A ticket, of the company when given, without its messages; null when there is none</summary>
    public async Task<TicketView?> Find(Guid id, string company, CancellationToken ct) =>
        (await Rows(new SqlText("true").Append($" and t.id = {id} and ({company} = '' or t.company_id = {company})"), "", ct))
            .FirstOrDefault() is { } row
            ? View(row)
            : null;

    /// <summary>The ticket with its messages, the oldest first, and their files</summary>
    public async Task<TicketView> Detail(Guid id, CancellationToken ct)
    {
        var row = (await Rows(new SqlText("true").Append($" and t.id = {id}"), "", ct)).FirstOrDefault() ?? throw Problem.NotFound().ToException();
        var messages = await db.Sql.List<SupportMessage>($"t.ticket_id = {id}", "t.created_at, t.id", ct);
        var ids = messages.Select(m => m.Id).ToArray();
        var files = (await db.Sql.List<SupportAttachment>($"t.message_id = any({ids})", "t.created_at, t.id", ct)).ToLookup(a => a.MessageId);
        return View(row, messages.Select(m => new MessageView(m.Id, m.Author, m.AuthorName, m.Body, m.CreatedAt,
            files[m.Id].Select(a => new AttachmentView(a.Id, a.FileName, a.ContentType, a.SizeBytes, urls.Presigned(a.StorageKey))).ToList()))
            .ToList());
    }

    /// <summary>Holds the ticket for a change, in the transaction; 404 when there is none (of the company, when given)</summary>
    public async Task<SupportTicket> Lock(Guid id, string company, CancellationToken ct) =>
        (await db.Sql.List<SupportTicket>(db.Sql.From<SupportTicket>($"t.id = {id} and ({company} = '' or t.company_id = {company})")
            .Push(" for update"), ct)).FirstOrDefault() ?? throw Problem.NotFound().ToException();

    /// <summary>Writes the message and its files (already stored)</summary>
    public async Task AddMessage(Guid ticket, string author, Guid? user, Guid? account, string authorName, string body,
        IReadOnlyList<StoredFile> files)
    {
        var now = Clock.Now();
        var id = Ids.New();
        await db.Sql.Insert(new SupportMessage
        {
            Id = id, TicketId = ticket, Author = author, UserId = user, AccountId = account, AuthorName = authorName, Body = body.Trim(),
            CreatedAt = now,
        });
        await db.Sql.InsertMany(files.Select(f => new SupportAttachment
        {
            Id = f.Id, MessageId = id, FileName = f.Name, ContentType = f.ContentType, SizeBytes = f.Size, StorageKey = f.Key, CreatedAt = now,
        }).ToList());
    }

    private static Dictionary<string, string> Payload(TicketView t, string body, string link)
    {
        var excerpt = body.Trim();
        var runes = excerpt.EnumerateRunes().ToList();
        if (runes.Count > ExcerptSize)
        {
            excerpt = string.Concat(runes.Take(ExcerptSize).Select(r => r.ToString())) + "…";
        }
        return new Dictionary<string, string>
        {
            ["number"] = t.Number.ToString(CultureInfo.InvariantCulture), ["company"] = t.CompanyName, ["subject"] = t.Subject,
            ["category"] = Categories[t.Category], ["excerpt"] = excerpt, ["link"] = link,
        };
    }

    /// <summary>E-mails the user of the ticket, when it still has one</summary>
    public async Task ToUser(TicketView t, string template, string body)
    {
        if (t.User?.Email is not { } email)
        {
            return;
        }
        var payload = Payload(t, body, $"{settings.WebUrl}/support/{t.Id}");
        payload["name"] = t.User.Name ?? "";
        await MailOutbox.Enqueue(db, t.CompanyId, email, template, payload);
    }

    /// <summary>E-mails the support team (SUPPORT_EMAIL), when there is one</summary>
    public async Task ToTeam(TicketView t, string template, string author, string body)
    {
        if (settings.SupportEmail.Length == 0)
        {
            return;
        }
        var payload = Payload(t, body, $"{settings.AdminUrl}/support/{t.Id}");
        payload["author"] = author;
        await MailOutbox.Enqueue(db, t.CompanyId, settings.SupportEmail, template, payload);
    }

    /// <summary>The kind of a file by its content (not by the name or the header): an image or a PDF, else null</summary>
    private static string? KindOf(byte[] d)
    {
        bool Starts(params byte[] magic) => d.Length >= magic.Length && d.AsSpan(0, magic.Length).SequenceEqual(magic);
        if (Starts(0xFF, 0xD8, 0xFF))
        {
            return "image/jpeg";
        }
        if (Starts(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        {
            return "image/png";
        }
        if (Starts("GIF87a"u8.ToArray()) || Starts("GIF89a"u8.ToArray()))
        {
            return "image/gif";
        }
        if (Starts("RIFF"u8.ToArray()) && d.Length > 12 && d.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }
        return Starts("%PDF-"u8.ToArray()) ? "application/pdf" : null;
    }

    [GeneratedRegex("[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeName();

    /// <summary>
    /// The name shown (the base of what was sent, up to 255 characters) and the one of the key
    /// (only safe characters, up to 80)
    /// </summary>
    private static (string Name, string Safe) FileName(string sent)
    {
        var name = sent.Replace('\\', '/').TrimEnd('/');
        name = name[(name.LastIndexOf('/') + 1)..].Trim();
        if (name is "" or ".")
        {
            name = "arquivo";
        }
        var runes = name.EnumerateRunes().ToList();
        if (runes.Count > 255)
        {
            name = string.Concat(runes.Take(255).Select(r => r.ToString()));
        }
        var safe = UnsafeName().Replace(name, "-").Trim('-', '.');
        if (safe.Length == 0)
        {
            safe = "arquivo";
        }
        return (name, safe.Length > 80 ? safe[^80..] : safe);
    }

    /// <summary>
    /// Writes the files to S3 under {company}/support/{ticket}/ (deleted with the company): 422 for
    /// an empty file or files above 10 MB in all, 415 for one that is not an image or a PDF
    /// </summary>
    public async Task<List<StoredFile>> Store(string company, Guid ticket, IReadOnlyList<SentFile> files, CancellationToken ct)
    {
        if (files.Sum(f => (long)f.Data.Length) > MaxFilesBytes)
        {
            throw Problem.Invalid("files", "os arquivos devem somar até 10 MB").ToException();
        }
        var kinds = new List<string>();
        for (var i = 0; i < files.Count; i++)
        {
            if (files[i].Data.Length == 0)
            {
                throw Problem.Invalid($"files[{i}]", "arquivo vazio").ToException();
            }
            kinds.Add(KindOf(files[i].Data) ?? throw new Problem(415, "unsupported_media_type", "Tipo de arquivo não suportado",
                "Envie imagens (JPEG, PNG, GIF ou WebP) ou PDF.").ToException());
        }
        var written = new List<StoredFile>();
        for (var i = 0; i < files.Count; i++)
        {
            var id = Ids.New();
            var (name, safe) = FileName(files[i].Name);
            var key = $"{company}/support/{ticket}/{id}/{safe}";
            try
            {
                await storage.Put(key, files[i].Data, kinds[i], "private, max-age=86400", ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await Remove(written);
                throw new Problem(503, "storage_unavailable", "Armazenamento indisponível",
                    "Não foi possível guardar os arquivos. Tente de novo.").ToException();
            }
            written.Add(new StoredFile(id, name, kinds[i], key, files[i].Data.Length));
        }
        return written;
    }

    /// <summary>Deletes the files again, when the transaction that refers to them fails</summary>
    public async Task Remove(IReadOnlyList<StoredFile> files)
    {
        foreach (var f in files)
        {
            try
            {
                await storage.Delete(f.Key, CancellationToken.None);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "A file of a support ticket was not deleted: {Key}", f.Key);
            }
        }
    }
}
