using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sales;
using Decisao.Desktop.Core.Sync;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Core.ServiceOrders;

public sealed record Equipment(string EquipmentType, string Brand = "", string Model = "", string SerialNumber = "", string Imei = "",
    string Accessories = "", string Condition = "");

public sealed record NewCustomer(string Name, string Document, string Phone);

public sealed record ServiceOrderDraft
{
    /// <summary>A customer kept here (CustomerId) or a new one (NewCustomer.Name).</summary>
    public string CustomerId { get; init; } = "";
    public string CustomerName { get; init; } = "";
    public NewCustomer NewCustomer { get; init; } = new("", "", "");
    public string ContactPhone { get; init; } = "";
    public string ReportedIssue { get; init; } = "";
    /// <summary>low, normal, high or urgent.</summary>
    public string Priority { get; init; } = "normal";
    /// <summary>null: no date promised.</summary>
    public DateTimeOffset? PromisedAt { get; init; }
    public IReadOnlyList<Equipment> Equipments { get; init; } = [];
}

public sealed record SavedOrder(string Id, string Code, string CustomerId);

public sealed record OrderRow(string Id, string Code, string Status, string Priority, string CustomerName, string OpenedAt,
    string PromisedAt, string Equipment, bool Pending);

public sealed record StockRow(string Warehouse, string Quantity, string Reserved, string Available);

/// <summary>
/// The service orders (docs/12 §4.3): the list kept by the sync, the detail as the API answered it,
/// and the opening at the counter, online or not: the customer (one kept here, or a new one that goes
/// up first in the queue), the equipments, the issue, the priority and the promised date. The order
/// is saved with a provisional code (D&lt;station&gt;-OS&lt;n&gt;) and its place in the queue in one
/// transaction, and the intake receipt comes out with that code. The rest of the life of an order
/// (diagnosis, approval, parts, completion, delivery) needs the connection in this phase.
/// </summary>
public static class ServiceOrderStore
{
    public static readonly string[] Priorities = ["low", "normal", "high", "urgent"];

    /// <summary>The filters of the list: "active" (not delivered nor cancelled), "" all, then each status.</summary>
    public static readonly string[] StatusFilters =
        ["active", "", "open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed", "delivered"];

    public static string StatusLabel(string status) => status switch
    {
        "active" => "Em aberto",
        "" => "Todas",
        "open" => "Aberta",
        "diagnosing" => "Em diagnóstico",
        "awaiting_approval" => "Aguardando aprovação",
        "approved" => "Aprovada",
        "in_progress" => "Em andamento",
        "awaiting_parts" => "Aguardando peças",
        "completed" => "Concluída",
        "delivered" => "Entregue",
        "cancelled" => "Cancelada",
        _ => status,
    };

    public static string PriorityLabel(string priority) => priority switch
    {
        "low" => "Baixa",
        "high" => "Alta",
        "urgent" => "Urgente",
        _ => "Normal",
    };

    static string Digits(string text) => new(text.Where(char.IsAsciiDigit).ToArray());

    /// <summary>What is wrong with the draft, "" when it can be saved.</summary>
    public static string Check(ServiceOrderDraft draft)
    {
        if (draft.CustomerId.Length == 0 && string.IsNullOrWhiteSpace(draft.NewCustomer.Name))
            return "Escolha o cliente ou cadastre um novo.";
        if (draft.CustomerId.Length == 0)
        {
            var d = Digits(draft.NewCustomer.Document);
            if (d.Length > 0 && d.Length != 11 && d.Length != 14)
                return "O CPF tem 11 dígitos e o CNPJ 14.";
        }
        if (string.IsNullOrWhiteSpace(draft.ReportedIssue))
            return "Descreva o defeito relatado.";
        if (draft.ReportedIssue.Length > 5000)
            return "O defeito passa de 5000 caracteres.";
        if (draft.Equipments.Count == 0)
            return "Informe pelo menos um equipamento.";
        if (draft.Equipments.Any(e => string.IsNullOrWhiteSpace(e.EquipmentType)))
            return "Informe o tipo de cada equipamento (ex.: Celular).";
        if (draft.PromisedAt is { } promised && promised < DateTimeOffset.Now)
            return "O prazo prometido já passou.";
        return "";
    }

    /// <summary>"25/11/2026 18:00", "25/11/2026" (18:00 of that day) or "" → null. FormatException on anything else.</summary>
    public static DateTimeOffset? ParsePromised(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return null;
        string[] formats = ["d/M/yyyy H:mm", "dd/MM/yyyy HH:mm", "d/M/yyyy", "dd/MM/yyyy"];
        if (!DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at))
            throw new FormatException("Digite o prazo como 25/11/2026 ou 25/11/2026 18:00.");
        if (!text.Contains(':'))
            at = at.Date.AddHours(18);
        return new DateTimeOffset(at);
    }

    /// <summary>The body of POST /service-orders.</summary>
    public static JsonObject Body(ServiceOrderDraft draft, string id, string customerId, string storeId, DateTimeOffset offlineAt)
    {
        var list = new JsonArray();
        foreach (var e in draft.Equipments)
            list.Add(new JsonObject
            {
                ["equipmentType"] = e.EquipmentType.Trim(),
                ["brand"] = Json.TextOrNull(e.Brand),
                ["model"] = Json.TextOrNull(e.Model),
                ["serialNumber"] = Json.TextOrNull(e.SerialNumber),
                ["imei"] = Json.TextOrNull(e.Imei),
                ["accessories"] = Json.TextOrNull(e.Accessories),
                ["condition"] = Json.TextOrNull(e.Condition),
            });
        return new JsonObject
        {
            ["id"] = id,
            ["storeId"] = storeId,
            ["customerId"] = customerId,
            ["reportedIssue"] = draft.ReportedIssue.Trim(),
            ["priority"] = draft.Priority.Length > 0 ? draft.Priority : "normal",
            ["contactPhone"] = Json.TextOrNull(draft.ContactPhone),
            ["promisedAt"] = draft.PromisedAt is { } promised ? Json.Iso(promised) : null,
            ["equipments"] = list,
            ["offlineAt"] = Json.Iso(offlineAt),
        };
    }

    /// <summary>Saves the order (and the new customer before it) and queues them.</summary>
    public static SavedOrder Save(LocalDb db, ServiceOrderDraft draft, string storeId, string station)
    {
        var problem = Check(draft);
        if (problem.Length > 0)
            throw new InvalidOperationException(problem);
        var at = DateTimeOffset.Now;
        var id = UuidV7.New();
        return db.InTransaction(() =>
        {
            var writer = new MirrorWriter(db);
            var customerId = draft.CustomerId;
            // The new customer goes first: the queue sends in order
            if (customerId.Length == 0)
            {
                customerId = UuidV7.New();
                var d = Digits(draft.NewCustomer.Document);
                var customer = new JsonObject
                {
                    ["id"] = customerId,
                    ["personType"] = d.Length == 14 ? "company" : "individual",
                    ["name"] = draft.NewCustomer.Name.Trim(),
                    ["document"] = Json.TextOrNull(d),
                    ["mobile"] = Json.TextOrNull(draft.NewCustomer.Phone),
                    ["isCustomer"] = true,
                };
                SyncEngine.Enqueue(db, "partner", customerId, customer);
                customer["active"] = true;
                writer.Upsert("partner", customer);
            }
            var body = Body(draft, id, customerId, storeId, at);
            var code = $"D{station}-OS{db.NextSequence("service_order_number"):000000}";
            SyncEngine.Enqueue(db, "service_order", id, body);
            // The local record, as the screens read it until the API answers
            var local = (JsonObject)body.DeepClone();
            local["code"] = code;
            local["status"] = "open";
            local["openedAt"] = Json.Iso(at);
            local["provisional"] = true;
            writer.Upsert("service_order", local);
            return new SavedOrder(id, code, customerId);
        });
    }

    /// <summary>The orders of the store kept here, newest first: by code, customer, equipment, serial or IMEI;
    /// status "" all, "active" the ones not delivered nor cancelled.</summary>
    public static List<OrderRow> Find(LocalDb db, string text, string status, string storeId, int limit = 200)
    {
        var sql = "SELECT o.id, o.code, o.status, o.opened_at, o.json, p.name, " +
            "(SELECT count(*) FROM outbox x WHERE x.entity_id = o.id AND x.status <> 'sent') " +
            "FROM service_order o LEFT JOIN partner p ON p.id = o.customer_id WHERE o.store_id = $store ";
        if (status == "active")
            sql += "AND o.status NOT IN ('delivered', 'cancelled') ";
        else if (status.Length > 0)
            sql += "AND o.status = $status ";
        if (text.Trim().Length > 0)
            sql += "AND (fold(o.code) LIKE $text ESCAPE '!' OR fold(p.name) LIKE $text ESCAPE '!' OR EXISTS (SELECT 1 FROM " +
                "json_each(o.json, '$.equipments') e WHERE fold(json_extract(e.value, '$.equipmentType')) LIKE $text ESCAPE '!' " +
                "OR fold(json_extract(e.value, '$.brand')) LIKE $text ESCAPE '!' OR fold(json_extract(e.value, '$.model')) LIKE $text ESCAPE '!' " +
                "OR fold(json_extract(e.value, '$.serialNumber')) LIKE $text ESCAPE '!' OR fold(json_extract(e.value, '$.imei')) LIKE $text ESCAPE '!')) ";
        sql += "ORDER BY o.opened_at DESC LIMIT $limit";
        return db.Rows(sql, r =>
        {
            var data = Json.Parse(r.GetString(4));
            var equipment = "";
            if (data.Array("equipments") is { Count: > 0 } list)
            {
                var e = list[0];
                equipment = $"{e.Str("equipmentType")} {e.Str("brand")} {e.Str("model")}".Trim();
                if (list.Count > 1)
                    equipment += $" (+{list.Count - 1})";
            }
            return new OrderRow(r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2),
                data.Str("priority") is { Length: > 0 } p ? p : "normal", r.IsDBNull(5) ? "" : r.GetString(5),
                Json.Local(r.IsDBNull(3) ? null : r.GetString(3)), Json.Local(data.Str("promisedAt")), equipment, r.GetInt64(6) > 0);
        }, "store", storeId, "status", status, "text", SaleStore.Pattern(text), "limit", limit);
    }

    /// <summary>The order as the API answered it, with the name and document of the customer, or null.</summary>
    public static JsonObject? Detail(LocalDb db, string id) =>
        db.Rows("SELECT o.json, p.name, p.document FROM service_order o LEFT JOIN partner p ON p.id = o.customer_id WHERE o.id = $id",
            r =>
            {
                var order = Json.Parse(r.GetString(0));
                order["customerName"] = r.IsDBNull(1) ? "" : r.GetString(1);
                order["customerDocument"] = r.IsDBNull(2) ? "" : r.GetString(2);
                return order;
            }, "id", id).FirstOrDefault();

    static void Field(List<string> lines, string name, string value)
    {
        if (value.Trim().Length > 0)
            lines.Add(name + ": " + value);
    }

    /// <summary>The text of the detail, for the screen and the copy.</summary>
    public static List<string> DetailLines(JsonObject order)
    {
        var lines = new List<string>();
        var code = order.Str("code");
        if (order.Bool("provisional"))
            code += " (provisório, ainda na fila de envio)";
        lines.Add("OS " + code);
        Field(lines, "Situação", StatusLabel(order.Str("status")));
        Field(lines, "Prioridade", PriorityLabel(order.Str("priority")));
        Field(lines, "Cliente", order.Str("customerName"));
        Field(lines, "Telefone", order.Str("contactPhone"));
        Field(lines, "Aberta em", Json.Local(order.Str("openedAt")));
        Field(lines, "Prometida para", Json.Local(order.Str("promisedAt")));
        lines.Add("");
        lines.Add("Defeito relatado");
        lines.Add(order.Str("reportedIssue"));
        foreach (var (field, title) in new[] { ("diagnosis", "Diagnóstico"), ("solution", "Solução") })
            if (order.Str(field).Length > 0)
            {
                lines.Add("");
                lines.Add(title);
                lines.Add(order.Str(field));
            }
        var equipments = order.Array("equipments") ?? [];
        for (var i = 0; i < equipments.Count; i++)
        {
            var e = equipments[i];
            lines.Add("");
            lines.Add($"Equipamento {i + 1}: {$"{e.Str("equipmentType")} {e.Str("brand")} {e.Str("model")}".Trim()}");
            Field(lines, "  Nº de série", e.Str("serialNumber"));
            Field(lines, "  IMEI", e.Str("imei"));
            Field(lines, "  Acessórios", e.Str("accessories"));
            Field(lines, "  Estado", e.Str("condition"));
        }
        if (order.Array("items") is { Count: > 0 } items)
        {
            lines.Add("");
            lines.Add("Peças e serviços");
            foreach (var item in items)
            {
                lines.Add($"  {item.Str("description")}  {FormatQuantity(ParseQuantity(item.Str("quantity")))} x " +
                    $"{FormatMoney(ParseMoney(item.Str("unitPrice")))} = {FormatMoney(ParseMoney(item.Str("total")))}");
                // The lots or serial numbers of a tracked part (docs/04 §6.3)
                if (Stock.Lots.Of(item) is { Count: > 0 } lots)
                    lines.Add("    Lotes: " + Stock.Lots.Summary(lots, Stock.Lots.Lot));
            }
            Field(lines, "Total", FormatMoney(ParseMoney(order.Str("total"))));
        }
        return lines;
    }

    /// <summary>The intake receipt.</summary>
    public static List<string> IntakeLines(string company, string store, string code, bool provisional, DateTimeOffset at,
        ServiceOrderDraft draft)
    {
        var lines = new List<string>();
        Receipt.Wrap(lines, company);
        if (store.Length > 0)
            Receipt.Wrap(lines, store);
        lines.Add(Receipt.Rule);
        lines.Add("OS " + code + (provisional ? " (provisório)" : ""));
        lines.Add("Entrada " + at.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        if (draft.PromisedAt is { } promised)
            lines.Add("Previsão " + promised.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        Receipt.Wrap(lines, "Cliente: " + (draft.CustomerName.Length > 0 ? draft.CustomerName : draft.NewCustomer.Name));
        if (draft.ContactPhone.Length > 0)
            lines.Add("Telefone: " + draft.ContactPhone);
        lines.Add(Receipt.Rule);
        for (var i = 0; i < draft.Equipments.Count; i++)
        {
            var e = draft.Equipments[i];
            Receipt.Wrap(lines, $"{i + 1}. {$"{e.EquipmentType} {e.Brand} {e.Model}".Trim()}");
            if (e.SerialNumber.Length > 0)
                Receipt.Wrap(lines, "   Série: " + e.SerialNumber);
            if (e.Imei.Length > 0)
                Receipt.Wrap(lines, "   IMEI: " + e.Imei);
            if (e.Accessories.Length > 0)
                Receipt.Wrap(lines, "   Acessórios: " + e.Accessories);
            if (e.Condition.Length > 0)
                Receipt.Wrap(lines, "   Estado: " + e.Condition);
        }
        lines.Add(Receipt.Rule);
        lines.Add("Defeito relatado:");
        Receipt.Wrap(lines, draft.ReportedIssue);
        lines.Add(Receipt.Rule);
        Receipt.Wrap(lines, "Apresente este comprovante para retirar o equipamento.");
        if (provisional)
            Receipt.Wrap(lines, "O número definitivo da OS sai quando ela chega no sistema.");
        lines.Add("");
        lines.Add("");
        lines.Add(new string('_', Receipt.Width));
        lines.Add("Assinatura do cliente");
        return lines;
    }

    /// <summary>The stock of a product in each warehouse, the default one first.</summary>
    public static List<StockRow> StockOf(LocalDb db, string productId) =>
        db.Rows("SELECT w.name, b.quantity, b.available, json_extract(b.json, '$.reserved') FROM stock_balance b " +
            "LEFT JOIN warehouse w ON w.id = b.warehouse_id WHERE b.product_id = $product " +
            "ORDER BY w.is_default DESC, w.name COLLATE NOCASE", r => new StockRow(
                r.IsDBNull(0) || r.GetString(0).Length == 0 ? "(depósito)" : r.GetString(0),
                FormatQuantity(ParseQuantity(r.IsDBNull(1) ? "" : r.GetString(1))),
                FormatQuantity(ParseQuantity(r.IsDBNull(3) ? "" : Convert.ToString(r.GetValue(3), CultureInfo.InvariantCulture))),
                FormatQuantity(ParseQuantity(r.IsDBNull(2) ? "" : r.GetString(2)))), "product", productId);
}
