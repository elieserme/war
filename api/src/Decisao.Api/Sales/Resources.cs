using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Registers;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Sales;

/// <summary>
/// Cash sessions (04 §8, §11.6): an operator opens one per store in a cash account; the
/// cash sales, withdrawals and supplies move it; closing compares the amount counted with
/// the expected one and posts the difference. Without cash_sessions.read_all an operator
/// only sees their own sessions.
/// </summary>
public sealed class CashSessionEndpoints : ApiEndpoint
{
    public const string ReadAll = "cash_sessions.read_all";

    public sealed class OpenRequest
    {
        [NotNull]
        public Guid? StoreId { get; set; }

        [NotNull]
        public Guid? FinancialAccountId { get; set; }

        [DecimalMin("0"), Digits(13, 2)]
        public decimal? OpeningAmount { get; set; }

        // The opening amount comes from this account (a transfer into the cash)
        public Guid? FromAccountId { get; set; }
    }

    public sealed class MoveRequest
    {
        [NotNull, DecimalMin("0", false), Digits(13, 2)]
        public decimal? Amount { get; set; }

        [Size(max: 255)]
        public string? Description { get; set; }
    }

    public sealed class CloseRequest
    {
        [NotNull, DecimalMin("0"), Digits(13, 2)]
        public decimal? ClosingAmountDeclared { get; set; }

        [Size(max: 5000)]
        public string? Notes { get; set; }
    }

    public sealed record Summary(Guid Id, string Status, decimal OpeningAmount, decimal CashSales, decimal Supplies,
        decimal Withdrawals, decimal Expected, List<CashSession.MethodTotal> Methods);

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/cash-sessions").WithTags("CashSession");
        group.On<CashSessionEndpoints>("GET", "/", e => e.List()).WithQuery("storeId", "status", "operatorId")
            .ProducesPage<CashSession>();
        group.On<CashSessionEndpoints>("GET", "/current", e => e.Current_()).Produces<CashSession>().ProducesNotFound();
        group.On<CashSessionEndpoints>("POST", "/open", e => e.Open()).AcceptsJson<OpenRequest>()
            .Produces<CashSession>(StatusCodes.Status201Created).ProducesConflict();
        group.On<CashSessionEndpoints>("GET", "/{id}", e => e.One()).Produces<CashSession>().ProducesNotFound();
        group.On<CashSessionEndpoints>("POST", "/{id}/withdrawal", e => e.Move(FinancialTransaction.Debit, "cash_withdrawal", "Sangria"))
            .AcceptsJson<MoveRequest>().ProducesTransition<FinancialTransaction>();
        group.On<CashSessionEndpoints>("POST", "/{id}/supply", e => e.Move(FinancialTransaction.Credit, "cash_supply", "Suprimento"))
            .AcceptsJson<MoveRequest>().ProducesTransition<FinancialTransaction>();
        group.On<CashSessionEndpoints>("GET", "/{id}/summary", e => e.SummaryOf()).Produces<Summary>().ProducesNotFound();
        group.On<CashSessionEndpoints>("POST", "/{id}/close", e => e.Close()).AcceptsJson<CloseRequest>()
            .ProducesTransition<CashSession>();
    }

    // Sessions, newest first
    private async Task<IResult> List()
    {
        var (page, size) = Pages.Of(Http.Request);
        var storeId = QueryGuid("storeId");
        var status = Query("status");
        var operatorId = await Can(ReadAll) ? QueryGuid("operatorId") : UserId;
        var rows = Db.Set<CashSession>().AsNoTracking();
        if (storeId is not null) rows = rows.Where(s => s.StoreId == storeId);
        if (status is not null) rows = rows.Where(s => s.Status == status);
        if (operatorId is not null) rows = rows.Where(s => s.OperatorId == operatorId);
        var total = await rows.LongCountAsync();
        var items = await rows.OrderByDescending(s => s.OpenedAt).Skip(page * size).Take(size).ToListAsync();
        return Pages.Response(Http, items, page, size, total);
    }

    // The open session of the user in the store
    private async Task<IResult> Current_()
    {
        var storeId = QueryGuid("storeId") ?? throw Problem.Validation("storeId", "Informe a loja.");
        var session = await Db.Set<CashSession>().AsNoTracking()
            .FirstOrDefaultAsync(s => s.OperatorId == UserId && s.StoreId == storeId && s.Status == "open");
        return Core.Http.Json(session ?? throw Problem.NotFound());
    }

    private async Task<IResult> One() => Core.Http.Json(await Get(PathId()));

    private async Task<CashSession> Get(Guid id)
    {
        var session = await Db.Set<CashSession>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
        if (session is null || !await Can(ReadAll) && session.OperatorId != UserId)
        {
            throw Problem.NotFound();
        }
        return session;
    }

    private async Task<IResult> Open()
    {
        var open = await Required<OpenRequest>("open");
        await Require("cash_sessions.open");
        var finance = new FinanceService(Db);
        var id = await InTransaction(async () =>
        {
            if (!await Db.Set<Store>().AnyAsync(s => s.Id == open.StoreId))
            {
                throw Problem.Validation("storeId", "Loja não encontrada.");
            }
            var account = await finance.RequireAccount(open.FinancialAccountId, "financialAccountId");
            if (account.Kind != "cash")
            {
                throw Problem.Validation("financialAccountId", "Informe uma conta do tipo caixa.");
            }
            if (await Db.Set<CashSession>().AnyAsync(s => s.OperatorId == UserId && s.StoreId == open.StoreId && s.Status == "open"))
            {
                throw Problem.Conflict("cash_session_open", "Você já tem um caixa aberto nesta loja.");
            }
            var session = new CashSession
            {
                Id = Ids.New(),
                StoreId = open.StoreId!.Value,
                FinancialAccountId = account.Id,
                OperatorId = UserId,
                OpenedAt = Clock.Now(),
                OpeningAmount = (open.OpeningAmount ?? 0m).ToScale(2),
            };
            Db.Add(session);
            if (open.FromAccountId is { } from && session.OpeningAmount > 0)
            {
                await finance.RequireAccount(from, "fromAccountId");
                if (from == account.Id)
                {
                    throw Problem.Validation("fromAccountId", "A origem deve ser outra conta.");
                }
                await Db.SaveChangesAsync();
                await finance.Post(from, FinancialTransaction.Debit, session.OpeningAmount, "cash_opening", "Abertura de caixa", session.Id);
                await finance.Post(account.Id, FinancialTransaction.Credit, session.OpeningAmount, "cash_opening", "Abertura de caixa",
                    session.Id);
            }
            return session.Id;
        });
        Db.ChangeTracker.Clear();
        return Core.Http.Created(Http, await Get(id),
            $"{Http.Request.Scheme}://{Http.Request.Host}{Http.Request.PathBase}/v1/cash-sessions/{id}");
    }

    private async Task<IResult> Move(string direction, string kind, string label)
    {
        var id = PathId();
        var move = await Required<MoveRequest>("move");
        await Require("cash_sessions.open");
        var transaction = await InTransaction(async () =>
        {
            var session = await LockOwnOpen(id);
            var description = string.IsNullOrWhiteSpace(move.Description) ? label : label + ": " + move.Description.Trim();
            return await new FinanceService(Db).Post(session.FinancialAccountId, direction, move.Amount!.Value, kind, description,
                session.Id);
        });
        return Core.Http.Json(transaction);
    }

    // Totals by payment method and the cash expected
    private async Task<IResult> SummaryOf()
    {
        var id = PathId();
        await Require("cash_sessions.open");
        return Core.Http.Json(await SummaryOf(Db, await Get(id)));
    }

    private async Task<IResult> Close()
    {
        var id = PathId();
        var close = await Required<CloseRequest>("close");
        await Require("cash_sessions.close");
        await InTransaction(async () =>
        {
            var session = await LockOwnOpen(id);
            var summary = await SummaryOf(Db, session);
            var declared = close.ClosingAmountDeclared!.Value.ToScale(2);
            session.ClosingAmountExpected = summary.Expected;
            session.ClosingAmountDeclared = declared;
            session.Difference = (declared - summary.Expected).ToScale(2);
            session.ClosingSummary = summary.Methods;
            session.Notes = close.Notes;
            if (session.Difference != 0)
            {
                var surplus = session.Difference > 0;
                await new FinanceService(Db).Post(session.FinancialAccountId, surplus ? FinancialTransaction.Credit : FinancialTransaction.Debit,
                    Math.Abs(session.Difference.Value), "cash_closing_adjustment", surplus ? "Sobra de caixa" : "Falta de caixa", session.Id);
            }
            session.Status = "closed";
            session.ClosedAt = Clock.Now();
        });
        Db.ChangeTracker.Clear();
        return Core.Http.Json(await Get(id));
    }

    // The user's own open session, locked (the operator closes their cash; read_all may close any)
    private async Task<CashSession> LockOwnOpen(Guid id)
    {
        if (!await Db.Lock<CashSession>(id))
        {
            throw Problem.NotFound();
        }
        var session = await Db.Set<CashSession>().FirstAsync(s => s.Id == id);
        if (!await Can(ReadAll) && session.OperatorId != UserId)
        {
            throw Problem.NotFound();
        }
        if (session.Status != "open")
        {
            throw Problem.Conflict("invalid_status", "O caixa já está fechado.");
        }
        return session;
    }

    /// <summary>
    /// expected = opening + cash sales + supplies − withdrawals (04 §11.6): the cash sales
    /// are posted net of the change, and their reversals count against them.
    /// </summary>
    public static async Task<Summary> SummaryOf(AppDb db, CashSession session)
    {
        var sales = 0.00m;
        var supplies = 0.00m;
        var withdrawals = 0.00m;
        var transactions = await db.Set<FinancialTransaction>().AsNoTracking()
            .Where(t => t.CashSessionId == session.Id && t.AccountId == session.FinancialAccountId && t.Kind != "cash_opening")
            .ToListAsync();
        foreach (var each in transactions)
        {
            switch (each.Kind)
            {
                case "cash_supply":
                    supplies += each.Amount;
                    break;
                case "cash_withdrawal":
                    withdrawals += each.Amount;
                    break;
                case "settlement" or "reversal":
                    sales += each.Signed();
                    break;
            }
        }
        var methods = await (
            from o in db.Set<SalesOrder>().IgnoreAutoIncludes()
            from p in o.Payments
            join m in db.Set<PaymentMethod>() on p.PaymentMethodId equals m.Id
            where o.CashSessionId == session.Id && o.Status == "completed"
            group p by new { m.Id, m.Name, m.Kind, m.SortOrder } into g
            orderby g.Key.SortOrder
            select new CashSession.MethodTotal
            {
                PaymentMethodId = g.Key.Id,
                Name = g.Key.Name,
                Kind = g.Key.Kind,
                Amount = g.Sum(x => x.Amount!.Value),
            }).ToListAsync();
        var expected = session.OpeningAmount + sales + supplies - withdrawals;
        return new Summary(session.Id, session.Status, session.OpeningAmount, sales, supplies, withdrawals, expected, methods);
    }
}

/// <summary>
/// Sales (04 §8, §11.3). Items and payments change while draft, quote or confirmed (the
/// reservation follows); POST with "complete": true creates and completes it at once (POS,
/// mobile). Without sales.view_all a seller only sees their own sales.
/// </summary>
public sealed class SalesOrderResource : DocumentResource<SalesOrder>
{
    public const string ViewAll = "sales.view_all";
    public const string ViewCost = "products.view_cost";

    public sealed class PaymentsRequest
    {
        [NotNull, Size(max: 20), Valid(ElementsNotNull = true)]
        public List<SalesOrderPayment?>? Payments { get; set; }
    }

    public sealed class CancelRequest
    {
        [NotBlank, Size(max: 1000)]
        public string? Reason { get; set; }
    }

    protected override string Permission => "sales";

    protected override IReadOnlyList<string> SearchFields => ["Code", "CustomerName", "CustomerDocument"];

    protected override ISet<string> ExtraParams => new HashSet<string> { "dateFrom", "dateTo" };

    protected override string StatusOf(SalesOrder entity) => entity.Status!;

    protected override ISet<string> EditableStatuses => new HashSet<string> { "draft", "quote", "confirmed" };

    private SalesService Sales => new(Db);

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<SalesOrderResource>("POST", "/calculate", r => r.Calculate()).AcceptsJson<SalesOrder>().Produces<SalesOrder>();
        group.On<SalesOrderResource>("POST", "/{id}/quote", r => r.Quote()).ProducesTransition<SalesOrder>();
        group.On<SalesOrderResource>("POST", "/{id}/confirm", r => r.Confirm()).ProducesTransition<SalesOrder>();
        group.On<SalesOrderResource>("POST", "/{id}/complete", r => r.CompleteOrder()).AcceptsJson<PaymentsRequest>()
            .ProducesTransition<SalesOrder>();
        group.On<SalesOrderResource>("POST", "/{id}/cancel", r => r.Cancel()).AcceptsJson<CancelRequest>()
            .ProducesTransition<SalesOrder>();
        group.On<SalesOrderResource>("POST", "/{id}/duplicate", r => r.Duplicate())
            .Produces<SalesOrder>(StatusCodes.Status201Created).ProducesNotFound();
        group.On<SalesOrderResource>("GET", "/{id}/print", r => r.Print()).Produces<SalesPrint.Document>().ProducesNotFound();
    }

    protected override async Task<IQueryable<SalesOrder>> Extra(IQueryable<SalesOrder> query)
    {
        if (!await Can(ViewAll))
        {
            var user = UserId;
            query = query.Where(o => o.SellerId == user);
        }
        var from = QueryDate("dateFrom");
        var to = QueryDate("dateTo");
        if (from is not null)
        {
            query = query.Where(o => o.IssueDate >= from);
        }
        if (to is not null)
        {
            query = query.Where(o => o.IssueDate <= to);
        }
        return query;
    }

    // Another seller's sale does not exist for whoever cannot see them all; costs need view_cost
    protected override async Task Present(SalesOrder entity)
    {
        await Visible(entity);
        if (!await Can(ViewCost))
        {
            HideCost(entity);
        }
    }

    private static void HideCost(SalesOrder order)
    {
        order.TotalCost = null;
        order.Items.ForEach(item => item.UnitCost = null);
    }

    private async Task Visible(SalesOrder order)
    {
        if (!await Can(ViewAll) && order.SellerId != UserId)
        {
            throw Problem.NotFound();
        }
    }

    protected override async Task KeepReadOnly(SalesOrder entity, SalesOrder? existing)
    {
        if (existing is not null)
        {
            await Visible(existing);
            entity.Number = existing.Number;
            entity.Code = existing.Code;
            entity.Status = existing.Status;
            entity.SellerId = await Can(ViewAll) && entity.SellerId is not null ? entity.SellerId : existing.SellerId;
            entity.CashSessionId = existing.CashSessionId;
            entity.ServiceOrderId = existing.ServiceOrderId;
            entity.ApprovedDiscountBy = existing.ApprovedDiscountBy;
            entity.ConfirmedAt = existing.ConfirmedAt;
            entity.Complete = null;
        }
        else if (entity.Number is null)
        {
            var next = await Db.NextNumber("sales_order");
            entity.Number = next.Number;
            entity.Code = next.Code;
            if (entity.Status != "quote")
            {
                entity.Status = "draft";
            }
            // Only who sees every sale sells in another's name
            if (entity.SellerId is null || !await Can(ViewAll))
            {
                entity.SellerId = UserId;
            }
            entity.CashSessionId = null;
            entity.ServiceOrderId = null;
            entity.ApprovedDiscountBy = null;
            entity.ConfirmedAt = null;
        }
        entity.CompletedAt = null;
        entity.CancelledAt = null;
        entity.CancelReason = null;
        entity.PaidAmount = 0m;
        entity.ChangeAmount = 0m;
        entity.TotalCost = 0m;
        entity.Items.ForEach(item => item.UnitCost = 0m);
    }

    protected override async Task ValidateDocument(SalesOrder entity, SalesOrder? existing)
    {
        if (!await Db.Set<Store>().AnyAsync(s => s.Id == entity.StoreId))
        {
            throw Problem.Validation("storeId", "Loja não encontrada.");
        }
        entity.WarehouseId ??= await Db.Set<Warehouse>().Where(w => w.StoreId == entity.StoreId && w.IsDefault)
                .Select(w => (Guid?)w.Id).FirstOrDefaultAsync()
            ?? throw Problem.Validation("warehouseId", "A loja não tem depósito padrão.");
        var warehouse = await new StockService(Db).RequireWarehouse(entity.WarehouseId, "warehouseId");
        if (warehouse.StoreId != entity.StoreId)
        {
            throw Problem.Validation("warehouseId", "O depósito deve ser da loja da venda.");
        }
        if (!warehouse.AllowSale)
        {
            throw Problem.Validation("warehouseId", "O depósito não permite venda.");
        }
        if (entity.CustomerId is { } customerId)
        {
            var customer = await Db.Set<Partner>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == customerId);
            if (customer is null || !customer.IsCustomer || !customer.Active)
            {
                throw Problem.Validation("customerId", "O parceiro não é um cliente ativo.");
            }
            if (string.IsNullOrWhiteSpace(entity.CustomerName))
            {
                entity.CustomerName = customer.Name;
            }
            entity.CustomerDocument ??= customer.Document;
        }
        if (entity.PaymentTermId is { } termId && !await Db.Set<PaymentTerm>().AnyAsync(t => t.Id == termId))
        {
            throw Problem.Validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        if (entity.Status == "quote" && entity.ValidUntil is null)
        {
            entity.ValidUntil = entity.IssueDate.AddDays(SalesService.QuoteValidityDays);
        }
        await SalesTotals.Compute(Db, entity);
        await ApproveDiscount(entity);
        // A confirmed sale moves its reservation to the new items
        if (existing is not null && existing.Status == "confirmed")
        {
            await Sales.Release(existing);
            await Sales.Reserve(entity);
        }
    }

    /// <summary>
    /// A discount above the limit needs sales.discount_override (04 §11.1); who grants it is
    /// recorded. The manager's approval token is still to come.
    /// </summary>
    private async Task ApproveDiscount(SalesOrder entity)
    {
        if (SalesTotals.DiscountPercentOf(entity) <= SalesService.MaxDiscountPercentWithoutApproval)
        {
            entity.ApprovedDiscountBy = null;
            return;
        }
        if (!await Can("sales.discount_override"))
        {
            throw Problem.Forbidden("discount_requires_approval",
                $"Desconto acima de {StockService.Plain(SalesService.MaxDiscountPercentWithoutApproval)}% exige aprovação.");
        }
        entity.ApprovedDiscountBy = UserId;
    }

    // POST with "complete": true
    protected override async Task AfterCreate(SalesOrder entity)
    {
        if (entity.Complete == true)
        {
            await Require("sales.complete");
            await Db.SaveChangesAsync();
            await Sales.Complete(entity, false);
        }
    }

    protected override async Task BeforeDelete(SalesOrder existing)
    {
        await Visible(existing);
        await base.BeforeDelete(existing);
        if (existing.Status == "confirmed")
        {
            await Sales.Release(existing);
        }
    }

    // draft → quote
    private Task<IResult> Quote() => Transition("sales.update", async order =>
    {
        await Visible(order);
        if (order.Status != "draft")
        {
            throw Problem.InvalidStatus(order.Status!, "orçar");
        }
        order.Status = "quote";
        order.ValidUntil ??= Clock.Today().AddDays(SalesService.QuoteValidityDays);
    });

    // draft or quote → confirmed, reserving the stock
    private Task<IResult> Confirm() => Transition("sales.update", async order =>
    {
        await Visible(order);
        if (order.Status != "draft" && order.Status != "quote")
        {
            throw Problem.InvalidStatus(order.Status!, "confirmar");
        }
        if (order.Status == "quote" && order.ValidUntil is { } validUntil && validUntil < Clock.Today())
        {
            throw Problem.Conflict("quote_expired", $"O orçamento venceu em {validUntil:yyyy-MM-dd}.");
        }
        await Sales.Reserve(order);
        order.Status = "confirmed";
        order.ConfirmedAt = Clock.Now();
    });

    // The payments given replace the sale's; without them, the sale's are used
    private async Task<IResult> CompleteOrder()
    {
        var payments = await Body<PaymentsRequest>(required: false, "payments");
        return await Transition("sales.complete", async order =>
        {
            await Visible(order);
            if (!EditableStatuses.Contains(order.Status!))
            {
                throw Problem.InvalidStatus(order.Status!, "concluir");
            }
            if (payments is not null)
            {
                order.Payments.Clear();
                foreach (var payment in payments.Payments!)
                {
                    payment!.Id = Ids.New();
                    order.Payments.Add(payment);
                }
            }
            await Db.SaveChangesAsync();
            await Sales.Complete(order, order.Status == "confirmed");
        });
    }

    // → cancelled, undoing the reservation or the completion
    private async Task<IResult> Cancel()
    {
        var cancel = await Required<CancelRequest>("cancel");
        return await Transition("sales.cancel", async order =>
        {
            await Visible(order);
            switch (order.Status)
            {
                case "draft" or "quote" or "expired":
                    break;
                case "confirmed":
                    await Sales.Release(order);
                    break;
                case "completed":
                    await Sales.CancelCompleted(order);
                    break;
                default:
                    throw Problem.InvalidStatus(order.Status!, "cancelar");
            }
            order.Status = "cancelled";
            order.CancelledAt = Clock.Now();
            order.CancelReason = cancel.Reason!.Trim();
        });
    }

    // A new draft with the items at the current prices
    private async Task<IResult> Duplicate()
    {
        var id = PathId();
        await Require("sales.create");
        var copy = await InTransaction(async () =>
        {
            var original = await Records.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id) ?? throw Problem.NotFound();
            await Visible(original);
            var order = new SalesOrder
            {
                Id = Ids.New(),
                Channel = original.Channel,
                CustomerId = original.CustomerId,
                CustomerName = original.CustomerName,
                CustomerDocument = original.CustomerDocument,
                StoreId = original.StoreId,
                WarehouseId = original.WarehouseId,
                PaymentTermId = original.PaymentTermId,
                DiscountPercent = original.DiscountPercent,
                GeneralDiscountAmount = original.DiscountPercent > 0 ? null : original.GeneralDiscountAmount,
                FreightAmount = original.FreightAmount,
                OtherAmount = original.OtherAmount,
                ShippingAddress = original.ShippingAddress,
                Notes = original.Notes,
                InternalNotes = original.InternalNotes,
            };
            foreach (var each in original.Items.OrderBy(i => i.Line))
            {
                order.Items.Add(new SalesOrderItem
                {
                    Id = Ids.New(),
                    ProductId = each.ProductId,
                    Quantity = each.Quantity,
                    DiscountPercent = each.DiscountPercent,
                    DiscountAmount = each.DiscountPercent > 0 ? null : each.DiscountAmount,
                    CommissionPercent = each.CommissionPercent,
                    Notes = each.Notes,
                });
            }
            await Validate(order, null);
            Db.Add(order);
            return order.Id;
        });
        return Core.Http.Created(Http, await Answer(copy),
            $"{Http.Request.Scheme}://{Http.Request.Host}{Http.Request.PathBase}/v1/sales-orders/{copy}");
    }

    // The cart of the POS: the totals of the sale, nothing saved
    private async Task<IResult> Calculate()
    {
        var order = await Required<SalesOrder>("order");
        await Require("sales.create");
        await SalesTotals.Compute(Db, order);
        order.Complete = null;
        if (!await Can(ViewCost))
        {
            HideCost(order);
        }
        return Core.Http.Json(order);
    }

    // The data of the printed sale
    private async Task<IResult> Print()
    {
        var id = PathId();
        await Require("sales.read");
        return Core.Http.Json(await SalesPrint.Of(Db, Current.CompanyId, await Answer(id)));
    }
}

/// <summary>
/// Quotes past their validity become expired (04 §11.3), every hour in every company. A
/// direct update: it makes no revision, as a job of the system.
/// </summary>
public static class QuoteExpiry
{
    public const long Lock = 1_101;

    public static async Task<int> Expire(Npgsql.NpgsqlDataSource data)
    {
        await using var connection = await data.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var expired = 0;
        if (await Mail.MailWorker.Lock(connection, transaction, Lock))
        {
            var companies = new List<string>();
            await using (var select = new Npgsql.NpgsqlCommand("select id from company", connection, transaction))
            await using (var reader = await select.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    companies.Add(reader.GetString(0));
                }
            }
            // Each company in its turn, as the day ends in its zone
            foreach (var company in companies)
            {
                await using var update = new Npgsql.NpgsqlCommand("""
                    update sales_order set status = 'expired', updated_at = now() where tenant_id = $1 and status = 'quote'
                    and valid_until < (now() at time zone 'America/Sao_Paulo')::date
                    """, connection, transaction);
                update.Parameters.AddWithValue(company);
                expired += await update.ExecuteNonQueryAsync();
            }
        }
        await transaction.CommitAsync();
        return expired;
    }
}
