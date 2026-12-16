using System.Globalization;
using System.Text;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Common;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Fiscal;
using Decisao.Api.Features.Partners;
using Decisao.Api.Features.Products;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.PurchaseReceipts;

// The import of the NF-e of the supplier (04 §7): the XML read by the API, given by the user or
// fetched by its key from the distribution of the DF-e (FiscalService.PurchaseXml). The preview
// says, for each item of the note, the product of the company it matches (by the barcode, or by
// the description the same supplier used in a past receipt, or by the supplier's code in a past
// order); the import makes the draft receipt with the products the user linked, the products
// they asked to create from the note and, when it is new, the supplier, all in one transaction.

public sealed record NfeImportProduct(Guid Id, string Name, string Sku, string? Barcode, string SalePrice, string Unit);

public sealed record NfeImportItem(int Number, string Code, string? Barcode, string Description, string? Ncm, string? Cest, string Cfop,
    string Unit, Guid? UnitId, string Quantity, string UnitCost, string DiscountAmount, string Total, NfeImportProduct? Product,
    string? Match);

public sealed record NfeImportSupplier(string Document, string PersonType, string Name, string? TradeName, string? StateRegistration,
    string? City, string? State, Guid? PartnerId, string? PartnerName, bool IsSupplier);

public sealed record NfeImportReceipt(Guid Id, string Code, string Status);

public sealed record NfeImportPreview(string Xml, string Key, string Number, string Series, string? IssueDate, NfeImportSupplier Supplier,
    string RecipientDocument, bool ForThisCompany, string ProductsTotal, string DiscountAmount, string FreightAmount, string OtherCosts,
    string Total, List<NfeImportItem> Items, NfeImportReceipt? Receipt);

[BodyName("body")]
public sealed class NfeXmlInput
{
    public string? Xml { get; init; }
}

[BodyName("body")]
public sealed class NfeKeyInput
{
    public string? Key { get; init; }
}

public sealed class NfeNewProductInput
{
    public string? Sku { get; init; }
    public string? Name { get; init; }
    public Guid? UnitId { get; init; }
    public Guid? CategoryId { get; init; }
    public Guid? BrandId { get; init; }
    public string? SalePrice { get; init; }
}

public sealed class NfeImportItemInput
{
    public int Number { get; init; }
    public Guid? ProductId { get; init; }
    public NfeNewProductInput? NewProduct { get; init; }
    public string? Quantity { get; init; }
    public string? NewSalePrice { get; init; }
}

[BodyName("body")]
public sealed class NfeImportInput
{
    public string? Xml { get; init; }
    public Guid? SupplierId { get; init; }
    public Guid? WarehouseId { get; init; }
    public Guid? PaymentTermId { get; init; }
    public Guid? FinancialCategoryId { get; init; }
    public bool? GeneratePayable { get; init; }
    public string? Notes { get; init; }
    public List<NfeImportItemInput>? Items { get; init; }
}

internal static class NfeImport
{
    public const string Create = "purchase_receipts.create";

    private static string Key(string text) => text.Trim().ToLower(CultureInfo.InvariantCulture);

    /// <summary>Documents of the same company: the same CNPJ root (head office and branches)</summary>
    private static bool SameRoot(string a, string b) => a.Length == 14 && b.Length == 14 ? a[..8] == b[..8] : a == b;

    private static async Task<Dictionary<string, Guid>> Units(AppDbContext db, CancellationToken ct)
    {
        var units = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var u in await db.Sql.List<Unit>(ct: ct))
        {
            units[u.Code.ToUpperInvariant()] = u.Id;
        }
        return units;
    }

    private sealed record Shown(Guid Id, string Name, string Sku, string? Barcode, decimal SalePrice, string Unit, string Key);

    /// <summary>The active products (p, with u its unit) that the joins and the where pick, with a key (the column given)</summary>
    private static Task<List<Shown>> ShownProducts(Sql sql, string key, string joins, FormattableString where, CancellationToken ct) =>
        sql.Rows(new SqlText("select p.id, p.name, p.sku, p.barcode, p.sale_price, u.code, " + key
                + " from product p join unit u on u.id = p.unit_id and u.tenant_id = p.tenant_id " + joins + " where p.tenant_id = ")
            .Value(sql.TenantId).Push(" and p.active and ").Append(where),
            r => new Shown(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetDecimal(4), r.GetString(5),
                r.IsDBNull(6) ? "" : r.GetString(6)), ct);

    /// <summary>The note with the products, the supplier and the receipt of the company it matches</summary>
    public static async Task<NfeImportPreview> Preview(AppDbContext db, string tenant, string xml, NfeNote n, CancellationToken ct)
    {
        var (freight, other) = n.Costs();
        var document = n.Emit.Document();
        var recipient = n.Dest.Document();
        var sql = db.Sql;
        var partner = await sql.First<Partner>($"t.document = {document}", ct: ct);
        var receipt = await sql.First<PurchaseReceipt>($"t.invoice_key = {n.Key} and t.status <> 'cancelled'", "t.created_at desc", ct) is { } r
            ? new NfeImportReceipt(r.Id, r.Code, r.Status) : null;
        var units = await Units(db, ct);
        var barcodes = n.Det.Select(d => d.Gtin()).OfType<string>().ToList();
        var descriptions = n.Det.Select(d => Key(d.Description)).ToList();
        var codes = n.Det.Select(d => d.Code.Trim()).ToList();
        var products = new Dictionary<Guid, NfeImportProduct>();
        var byBarcode = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var p in await ShownProducts(sql, "null", "", $"p.barcode = any({barcodes.ToArray()})", ct))
        {
            products[p.Id] = new NfeImportProduct(p.Id, p.Name, p.Sku, p.Barcode, NfeNote.Fixed(p.SalePrice, 2), p.Unit);
            byBarcode[p.Barcode!] = p.Id;
        }
        Dictionary<string, Guid> byDescription = new(StringComparer.Ordinal), byCode = new(StringComparer.Ordinal);
        if (partner is not null)
        {
            // What the supplier sent before: the description of the item kept by the receipt (the
            // import keeps the one of the note), and the supplier's code of the order items
            var history = (await ShownProducts(sql, "lower(ri.description)",
                    "join purchase_receipt_item ri on ri.product_id = p.id and ri.tenant_id = p.tenant_id join purchase_receipt r on r.id = ri.receipt_id and r.tenant_id = p.tenant_id",
                    $"r.supplier_id = {partner.Id} and r.status <> 'cancelled' and lower(ri.description) = any({descriptions.ToArray()}) order by r.created_at desc", ct))
                .Select(p => new { p.Key, Product = p });
            foreach (var h in history)
            {
                products.TryAdd(h.Product.Id, new NfeImportProduct(h.Product.Id, h.Product.Name, h.Product.Sku, h.Product.Barcode,
                    NfeNote.Fixed(h.Product.SalePrice, 2), h.Product.Unit));
                byDescription.TryAdd(h.Key, h.Product.Id);
            }
            var ordered = (await ShownProducts(sql, "oi.supplier_sku",
                    "join purchase_order_item oi on oi.product_id = p.id and oi.tenant_id = p.tenant_id join purchase_order o on o.id = oi.purchase_order_id and o.tenant_id = p.tenant_id",
                    $"o.supplier_id = {partner.Id} and oi.supplier_sku = any({codes.ToArray()}) order by o.created_at desc", ct))
                .Select(p => new { p.Key, Product = p });
            foreach (var h in ordered)
            {
                products.TryAdd(h.Product.Id, new NfeImportProduct(h.Product.Id, h.Product.Name, h.Product.Sku, h.Product.Barcode,
                    NfeNote.Fixed(h.Product.SalePrice, 2), h.Product.Unit));
                byCode.TryAdd(h.Key, h.Product.Id);
            }
        }
        var items = new List<NfeImportItem>();
        for (var i = 0; i < n.Det.Count; i++)
        {
            var d = n.Det[i];
            var (quantity, value) = (NfeNote.Amount(d.Quantity), NfeNote.Amount(d.Value));
            var unit = d.Unit.Trim().ToUpperInvariant();
            var barcode = d.Gtin();
            var code = d.Code.Trim();
            (NfeImportProduct? Product, string? Match) found = (null, null);
            if (barcode is not null && byBarcode.TryGetValue(barcode, out var a))
            {
                found = (products[a], "barcode");
            }
            else if (byDescription.TryGetValue(Key(d.Description), out var b))
            {
                found = (products[b], "history");
            }
            else if (byCode.TryGetValue(code, out var c))
            {
                found = (products[c], "supplier_code");
            }
            items.Add(new NfeImportItem(int.TryParse(d.Number.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                    ? number
                    : i + 1, code, barcode, NfeNote.Limit(d.Description, 255), NfeNote.NcmOf(d.Ncm), NfeNote.CestOf(d.Cest), d.Cfop.Trim(), unit,
                units.TryGetValue(unit, out var unitId) ? unitId : null, NfeNote.Fixed(quantity, 4),
                NfeNote.Fixed(NfeNote.UnitCost(value, quantity), 4), NfeNote.Fixed(NfeNote.Amount(d.Discount), 2), NfeNote.Fixed(value, 2),
                found.Product, found.Match));
        }
        return new NfeImportPreview(xml, n.Key, n.Number.Trim(), n.Series.Trim(), n.IssueDay(),
            new NfeImportSupplier(document, NfeNote.PersonType(document), NfeNote.Limit(n.Emit.Name, 255),
                NfeNote.Optional(NfeNote.Limit(n.Emit.TradeName, 255)), NfeNote.Optional(NfeNote.Limit(n.Emit.Ie, 30)),
                NfeNote.Optional(n.Emit.City), NfeNote.Optional(n.Emit.State), partner?.Id, partner?.Name, partner?.IsSupplier ?? false),
            recipient, recipient.Length == 0 || SameRoot(recipient, tenant), NfeNote.Fixed(NfeNote.Amount(n.ProductsTotal), 2),
            NfeNote.Fixed(NfeNote.Amount(n.DiscountTotal), 2), NfeNote.Fixed(freight, 2), NfeNote.Fixed(other, 2),
            NfeNote.Fixed(NfeNote.Amount(n.Total), 2), items, receipt);
    }

    // ---- the import

    /// <summary>The 422 of a record made by the import, its fields under prefix</summary>
    private static ProblemException Prefixed(ProblemException e, string prefix) => e.Problem.Errors is { Count: > 0 } errors
        ? (e.Problem with { Errors = new SortedDictionary<string, List<string>>(errors.ToDictionary(f => prefix + "." + f.Key, f => f.Value),
            StringComparer.Ordinal) }).ToException()
        : e;

    /// <summary>The checks of the body of POST /{resource} (FluentValidation), as a 422</summary>
    private static void Check<T>(IValidator<T> validator, T request)
    {
        var result = validator.Validate(request);
        if (!result.IsValid)
        {
            throw Problem.Validation(result.Errors.GroupBy(e => ValidationProblems.FieldName(e.PropertyName))
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToList())).ToException();
        }
    }

    /// <summary>Makes a record as POST /{resource} does (the rules, the hooks, the history); the messages name the fields under prefix</summary>
    private static async Task<Guid> CreateRecord<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource,
        IValidator<TRequest> validator, CrudContext context, TRequest request, string? prefix)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        try
        {
            Check(validator, request);
            return (await Crud.Insert(resource, context, request, Ids.New())).Id;
        }
        catch (ProblemException e) when (prefix is not null)
        {
            throw Prefixed(e, prefix);
        }
    }

    private static readonly PartnerResource Partners = new();
    private static readonly ProductResource Products = new();
    public static readonly PurchaseReceiptResource Receipts = new();

    /// <summary>The partner of the issuer of the note</summary>
    private static PartnerRequest SupplierOf(NfeParty emit)
    {
        var document = emit.Document();
        var phone = Cnpj.OnlyDigits(emit.Phone);
        var state = emit.State.Trim().ToUpperInvariant();
        List<PartnerAddressRequest>? addresses = null;
        if (emit.Street.Trim().Length > 0 && emit.City.Trim().Length > 0 && Cnpj.IsValidState(state))
        {
            var zip = Cnpj.OnlyDigits(emit.ZipCode);
            var ibge = Cnpj.OnlyDigits(emit.CityCode);
            addresses =
            [
                new PartnerAddressRequest
                {
                    Kind = "main", Street = NfeNote.Limit(emit.Street, 255), City = NfeNote.Limit(emit.City, 255), State = state, Country = "BR",
                    IsDefault = true, ZipCode = zip.Length == 8 ? zip : null, CityIbgeCode = ibge.Length == 7 ? ibge : null,
                    Number = NfeNote.Optional(NfeNote.Limit(emit.Number, 20)), Complement = NfeNote.Optional(NfeNote.Limit(emit.Complement, 255)),
                    District = NfeNote.Optional(NfeNote.Limit(emit.District, 255)),
                },
            ];
        }
        return new PartnerRequest
        {
            PersonType = NfeNote.PersonType(document), Document = document, Name = NfeNote.Limit(emit.Name, 255), IsSupplier = true,
            IsCustomer = false, TradeName = NfeNote.Optional(NfeNote.Limit(emit.TradeName, 255)),
            StateRegistration = emit.Ie.Trim().Length > 0 ? NfeNote.Limit(emit.Ie, 30) : null,
            Phone = phone.Length > 0 ? NfeNote.Limit(phone, 20) : null, Addresses = addresses,
        };
    }

    /// <summary>
    /// The supplier of the receipt: the one given, the partner with the document of the issuer
    /// (made a supplier when it was only a customer) or a new one
    /// </summary>
    private static async Task<Guid> Supplier(CrudContext context, NfeImportInput input, NfeNote n, CancellationToken ct)
    {
        if (input.SupplierId is { } given)
        {
            return given;
        }
        var document = n.Emit.Document();
        var sql = context.Sql;
        await sql.Execute($"select 1 from partner where tenant_id = {context.Caller.CompanyId} and document = {document} for update", ct);
        if ((await Crud.Read(Partners, sql, sql.From<Partner>($"t.document = {document}").Append($" limit 1"), ct)).FirstOrDefault() is { } partner)
        {
            if (partner is { IsSupplier: true, Active: true })
            {
                return partner.Id;
            }
            context.Caller.Require("partners.update");
            (partner.IsSupplier, partner.Active) = (true, true);
            await sql.Update(partner, ct);
            context.Trail.Record(Partners.Entity, partner.Id, RevType.Update, Partners.Snapshot(partner));
            return partner.Id;
        }
        context.Caller.Require("partners.create");
        return await CreateRecord(Partners, new PartnerValidator(), context, SupplierOf(n.Emit), "supplier");
    }

    /// <summary>
    /// The SKU for a new product: the one given (422 when taken), or the supplier's code of the
    /// item (with -2, -3... when taken)
    /// </summary>
    private static async Task<string> FreeSku(AppDbContext db, string? given, string code, HashSet<string> used, string field,
        CancellationToken ct)
    {
        async Task<bool> Taken(string sku) => used.Contains(sku) || await db.Sql.Exists<Product>($"t.sku = {sku}", ct);
        if (given is { } g && g.Trim().Length > 0)
        {
            var sku = NfeNote.Limit(g, 60).ToUpperInvariant();
            if (await Taken(sku))
            {
                throw Problem.Invalid(field, "Já existe um produto com este SKU.").ToException();
            }
            used.Add(sku);
            return sku;
        }
        var stem = NfeNote.Limit(code, 55).ToUpperInvariant();
        if (stem.Length == 0)
        {
            stem = "NF";
        }
        for (var i = 1; i < 1000; i++)
        {
            var sku = i > 1 ? $"{stem}-{i}" : stem;
            if (!await Taken(sku))
            {
                used.Add(sku);
                return sku;
            }
        }
        throw Problem.Invalid(field, "Informe o SKU do produto.").ToException();
    }

    private static decimal? Price(string? text, string field)
    {
        if (text is null || text.Trim().Length == 0)
        {
            return null;
        }
        return decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var d)
            ? d
            : throw Problem.Invalid(field, "Valor inválido.").ToException();
    }

    /// <summary>Makes the product of an item of the note</summary>
    private static async Task<Guid> Product(CrudContext context, NfeDet d, NfeNewProductInput given, decimal cost,
        Dictionary<string, Guid> units, HashSet<string> used, HashSet<string> barcodes, string prefix, CancellationToken ct)
    {
        var db = context.Db;
        var sku = await FreeSku(db, given.Sku, d.Code, used, prefix + ".sku", ct);
        var name = given.Name is { } n && n.Trim().Length > 0 ? NfeNote.Limit(n, 255) : NfeNote.Limit(d.Description, 255);
        var unit = d.Unit.Trim().ToUpperInvariant();
        var unitId = given.UnitId
            ?? (units.TryGetValue(unit, out var byCode) ? byCode : units.TryGetValue("UN", out var un) ? un : (Guid?)null)
            ?? throw Problem.Invalid(prefix + ".unitId", "Escolha a unidade do produto.").ToException();
        var salePrice = Price(given.SalePrice, prefix + ".salePrice") ?? 0m;
        string? barcode = null;
        if (d.Gtin() is { } gtin && !barcodes.Contains(gtin) && !await db.Sql.Exists<Product>($"t.barcode = {gtin}", ct))
        {
            barcode = gtin;
            barcodes.Add(gtin);
        }
        var request = new ProductRequest
        {
            Sku = sku, Name = name, CostPrice = cost, Kind = "product", UnitId = unitId, CategoryId = given.CategoryId,
            BrandId = given.BrandId, SalePrice = salePrice, Barcode = barcode, Ncm = NfeNote.NcmOf(d.Ncm), Cest = NfeNote.CestOf(d.Cest),
        };
        return await CreateRecord(Products, new ProductValidator(), context, request, prefix);
    }


    /// <summary>
    /// The lots of the item of the note (rastro) for a product tracked by lot, when they add to
    /// the quantity received; null otherwise (the user gives them before confirming; 04 §6.3)
    /// </summary>
    private static async Task<List<Stock.LotInput?>?> NoteLots(AppDbContext db, NfeDet d, Guid product, decimal quantity, CancellationToken ct)
    {
        if (d.Lots.Count == 0
            || (await db.Sql.Find<Product>(product, ct))?.Tracking != Stock.Tracking.Lot)
        {
            return null;
        }
        var lots = new List<Stock.LotInput?>();
        foreach (var l in d.Lots)
        {
            var q = NfeNote.Amount(l.Quantity);
            if (l.Number.Trim().Length == 0 || q <= 0)
            {
                return null;
            }
            lots.Add(new Stock.LotInput
            {
                Code = NfeNote.Limit(l.Number.Trim(), 60), Quantity = NfeNote.Round(q, 4), ExpirationDate = Day(l.Expiration),
                ManufacturingDate = Day(l.Manufacturing),
            });
        }
        return NfeNote.Round(lots.Sum(l => l!.Quantity ?? 0), 4) == NfeNote.Round(quantity, 4) ? lots : null;
    }

    private static string? Day(string text) =>
        text.Trim() is { Length: >= 10 } t && DateOnly.TryParseExact(t[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? t[..10]
            : null;
    /// <summary>The draft receipt of the note, with the products to create and the supplier when new; its id</summary>
    public static async Task<Guid> Import(CrudContext context, NfeImportInput input, NfeNote n, CancellationToken ct)
    {
        var caller = context.Caller;
        var db = context.Db;
        // Each item of the note once, linked to a product or to be created
        var rows = input.Items ?? [];
        var given = new Dictionary<int, int>();
        for (var i = 0; i < rows.Count; i++)
        {
            var item = rows[i];
            if (item.Number < 1 || item.Number > n.Det.Count || given.ContainsKey(item.Number))
            {
                throw Problem.Invalid($"items[{i}].number", "Item da nota inválido ou repetido.").ToException();
            }
            if (item.ProductId is null == item.NewProduct is null)
            {
                throw Problem.Invalid($"items[{i}].productId", "Escolha o produto do item ou marque para cadastrar.").ToException();
            }
            given[item.Number] = i;
        }
        for (var number = 1; number <= n.Det.Count; number++)
        {
            if (!given.ContainsKey(number))
            {
                throw Problem.Invalid("items", $"Falta o produto do item {number} da nota.").ToException();
            }
        }
        if (rows.Any(r => r.NewProduct is not null))
        {
            caller.Require("products.create");
        }
        var existing = (await db.Sql.First<PurchaseReceipt>($"t.invoice_key = {n.Key} and t.status <> 'cancelled'", ct: ct))?.Code;
        if (existing is not null)
        {
            throw Problem.Conflict("nfe_already_received", $"Esta nota já está no recebimento {existing}.").ToException();
        }
        var supplier = await Supplier(context, input, n, ct);
        var units = await Units(db, ct);
        HashSet<string> used = new(StringComparer.Ordinal), barcodes = new(StringComparer.Ordinal);
        var items = new List<PurchaseReceiptItemRequest>();
        for (var number = 1; number <= n.Det.Count; number++)
        {
            var (d, index) = (n.Det[number - 1], given[number]);
            var item = rows[index];
            var field = $"items[{index}]";
            var quantity = NfeNote.Amount(d.Quantity);
            if (item.Quantity is { } text && text.Trim().Length > 0)
            {
                if (!decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                        CultureInfo.InvariantCulture, out var q) || q <= 0)
                {
                    throw Problem.Invalid(field + ".quantity", "Quantidade inválida.").ToException();
                }
                quantity = q;
            }
            quantity = NfeNote.Round(quantity, 4);
            var cost = NfeNote.UnitCost(NfeNote.Amount(d.Value), quantity);
            var product = item.ProductId ?? await Product(context, d, item.NewProduct!, cost, units, used, barcodes, field + ".newProduct", ct);
            var price = Price(item.NewSalePrice, $"items[{number - 1}].newSalePrice");
            items.Add(new PurchaseReceiptItemRequest
            {
                ProductId = product, Description = NfeNote.Limit(d.Description, 255), Quantity = quantity, UnitCost = cost,
                DiscountAmount = NfeNote.Round(NfeNote.Amount(d.Discount), 2), UpdateSalePrice = price is not null, NewSalePrice = price,
                Lots = await NoteLots(context.Db, d, product, quantity, ct),
            });
        }
        var (freight, other) = n.Costs();
        var receipt = new PurchaseReceiptRequest
        {
            SupplierId = supplier, WarehouseId = input.WarehouseId, InvoiceNumber = NfeNote.Limit(n.Number, 20),
            InvoiceSeries = NfeNote.Limit(n.Series, 5), InvoiceKey = n.Key, FreightAmount = freight, OtherCosts = other,
            InvoiceDate = n.IssueDay() is { } day ? DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            PaymentTermId = input.PaymentTermId, FinancialCategoryId = input.FinancialCategoryId, GeneratePayable = input.GeneratePayable ?? true,
            Notes = input.Notes, Items = items,
        };
        // The fields of the receipt are those of the request
        return await CreateRecord(Receipts, new PurchaseReceiptValidator(), context, receipt, null);
    }

    public static void AfterWrite(IServiceProvider services)
    {
        Products.AfterWrite(services);
        Partners.AfterWrite(services);
        Receipts.AfterWrite(services);
    }
}

/// <summary>POST /v1/purchase-receipts/parse-nfe-xml: the preview of the XML given</summary>
public sealed class ParseNfeXml : Endpoint<NfeXmlInput, NfeImportPreview>
{
    public override void Configure() => Post("/v1/purchase-receipts/parse-nfe-xml");

    public override async Task HandleAsync(NfeXmlInput input, CancellationToken ct)
    {
        var caller = await this.Caller(NfeImport.Create);
        if (string.IsNullOrWhiteSpace(input.Xml))
        {
            throw Problem.Invalid("xml", "Envie o XML da NF-e.").ToException();
        }
        var note = NfeNote.Read(input.Xml);
        await Send.OkAsync(await NfeImport.Preview(Resolve<AppDbContext>(), caller.CompanyId, input.Xml, note, ct), ct);
    }
}

/// <summary>POST /v1/purchase-receipts/nfe-by-key: the preview of the NF-e of the key, from the SEFAZ</summary>
public sealed class NfeByKey(FiscalService fiscal) : Endpoint<NfeKeyInput, NfeImportPreview>
{
    public override void Configure() => Post("/v1/purchase-receipts/nfe-by-key");

    public override async Task HandleAsync(NfeKeyInput input, CancellationToken ct)
    {
        var caller = await this.Caller(NfeImport.Create);
        var key = new string((input.Key ?? "").Where(char.IsAsciiDigit).ToArray());
        if (!NfeNote.ValidKey(key))
        {
            throw Problem.Invalid("key", "Chave de acesso inválida: são 44 dígitos.").ToException();
        }
        var xml = Encoding.UTF8.GetString(await fiscal.PurchaseXml(caller.CompanyId, caller.UserId, key, ct));
        var note = NfeNote.Read(xml);
        await Send.OkAsync(await NfeImport.Preview(Resolve<AppDbContext>(), caller.CompanyId, xml, note, ct), ct);
    }
}

/// <summary>
/// POST /v1/purchase-receipts/import-nfe: the draft receipt of the note, with the products to
/// create and the supplier when new, in one transaction → 201 with the receipt
/// </summary>
public sealed class ImportNfe : Endpoint<NfeImportInput, PurchaseReceiptResponse>
{
    public override void Configure() => Post("/v1/purchase-receipts/import-nfe");

    public override async Task HandleAsync(NfeImportInput input, CancellationToken ct)
    {
        var caller = await this.Caller(NfeImport.Create);
        var note = NfeNote.Read(input.Xml ?? "");
        var context = this.Context(caller);
        Guid id;
        await using (var write = await Resolve<Writes>().Begin(caller.CompanyId, caller.UserId, ct))
        {
            id = await NfeImport.Import(context, input, note, ct);
            await write.Commit(ct);
        }
        NfeImport.AfterWrite(HttpContext.RequestServices);
        var answer = await Crud.Stored(NfeImport.Receipts, context.Sql, id, ct);
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/purchase-receipts/" + id;
        await Send.ResponseAsync(NfeImport.Receipts.Present(answer, caller), 201, ct);
    }
}
