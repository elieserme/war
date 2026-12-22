using Decisao.Domain.Commercial;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

public sealed class IdTests
{
    /// <summary>Checks local UUID ordering when multiple IDs share a timestamp.</summary>
    [Fact]
    public void GeneratesMonotonicV7()
    {
        var previous = Guid.Empty;
        for (int i = 0; i < 5000; ++i)
        {
            var next = Ids.New();
            Assert.True(Ids.IsV7(next) && next.CompareTo(previous) > 0);
            previous = next;
        }
    }
}

// Use only a dedicated disposable PostgreSQL instance. Each fixture owns a random DB and login.
public sealed class Database : IAsyncLifetime
{
    private readonly string name = "foundation_" + Guid.NewGuid().ToString("N");
    private NpgsqlConnection admin = null!;
    public string Connection { get; private set; } = null!;
    public NpgsqlDataSource Source { get; private set; } = null!;
    public CompanySession Session => new(Source);
    public Guid UpgradeReceipt { get; } = Ids.New();
    public Guid UpgradePart { get; } = Ids.New();
    public Guid UpgradeTenant { get; } = Ids.New();
    public Guid UpgradeCompany { get; } = Ids.New();
    public Guid TenantId { get; } = Ids.New();
    public Guid SecondTenantId { get; } = Ids.New();
    /// <summary>Builds an isolated company context under the supplied tenant.</summary>
    public CompanyScope Scope(Guid tenant) => new(tenant, Ids.New(), Ids.New(), Ids.New());

    /// <summary>Prepares the disposable PostgreSQL test database and scoped access.</summary>
    public async Task InitializeAsync()
    {
        var config = Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN")
            ?? throw new InvalidOperationException("Set DECISAO_TEST_ADMIN to a disposable PostgreSQL cluster.");
        var cs = new NpgsqlConnectionStringBuilder(config) { Pooling = false };
        admin = new NpgsqlConnection(cs.ConnectionString);
        await admin.OpenAsync();
        var password = Guid.NewGuid().ToString("N");
        await Execute(admin, $"CREATE ROLE {name} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}'");
        await Execute(admin, $"CREATE DATABASE {name}");
        cs.Database = name;
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var context = new DesignFactory().CreateDbContext([]);
        context.Database.SetDbConnection(owner);
        await context.GetService<IMigrator>().MigrateAsync("20261217110535_CommercialCatalog");
        var site = Ids.New();
        await using (var upgrade = await owner.BeginTransactionAsync())
        {
            await Execute(owner, $"""
                SELECT set_config('app.tenant_id','{UpgradeTenant}',true),
                       set_config('app.company_id','{UpgradeCompany}',true);
                INSERT INTO saas.tenant(id,name) VALUES ('{UpgradeTenant}','Upgrade');
                INSERT INTO organization.company(tenant_id,id,document,legal_name)
                    VALUES ('{UpgradeTenant}','{UpgradeCompany}','00000000888','Upgrade');
                INSERT INTO organization.store(tenant_id,company_id,id,name)
                    VALUES ('{UpgradeTenant}','{UpgradeCompany}','{site}','Upgrade');
                INSERT INTO inventory.warehouse(tenant_id,company_id,store_id,id,name) VALUES
                    ('{UpgradeTenant}','{UpgradeCompany}','{site}','{Ids.New()}','A'),
                    ('{UpgradeTenant}','{UpgradeCompany}','{site}','{Ids.New()}','B');
                """);
            await upgrade.CommitAsync();
        }
        await context.GetService<IMigrator>().MigrateAsync("20261217113953_Purchasing");
        var supplier = Ids.New();
        await using (var upgrade = await owner.BeginTransactionAsync())
        {
            await Execute(owner, $"""
                SELECT set_config('app.tenant_id','{UpgradeTenant}',true),
                       set_config('app.company_id','{UpgradeCompany}',true);
                INSERT INTO catalog.partner(tenant_id,company_id,id,person_type,name,ie_indicator,is_customer,
                    is_supplier,credit_limit,tags,active,addresses,contacts,deleted)
                VALUES ('{UpgradeTenant}','{UpgradeCompany}','{supplier}','company','Upgrade','non_contributor',
                    false,true,0,ARRAY[]::text[],true,'[]','[]',false);
                INSERT INTO purchasing.document(tenant_id,company_id,id,kind,number,status,actor_id,fingerprint,
                    warehouse_id,store_id,supplier_id,supplier_name,issue_date,freight_amount,insurance_amount,
                    other_costs,discount_amount,subtotal,total,generate_payable,lines)
                SELECT tenant_id,company_id,'{UpgradeReceipt}','receipt',1,'confirmed','{Ids.New()}','upgrade',
                    id,store_id,'{supplier}','Upgrade','2026-11-01',0,0,0,0,100,100,true,'[]'
                FROM inventory.warehouse WHERE store_id='{site}' AND is_default;
                INSERT INTO purchasing.payable(tenant_id,company_id,id,receipt_id,number,due_date,amount,paid,credited,cancelled)
                VALUES ('{UpgradeTenant}','{UpgradeCompany}','{UpgradePart}','{UpgradeReceipt}',1,'2026-12-01',100,0,0,false);
                """);
            await upgrade.CommitAsync();
        }
        await context.GetService<IMigrator>().MigrateAsync("20261221014547_CancelMonthlyPlan");
        var operation = Ids.New();
        var invoice = Ids.New();
        await using (var seed = new NpgsqlCommand("""
            INSERT INTO saas.subscription (tenant_id,plan_version_id,user_limit)
                VALUES (@tenant,@plan,2) ON CONFLICT DO NOTHING;
            INSERT INTO saas.monthly_contract (tenant_id,company_id,operation_id,requested_by,confirmed_at,starts_at,price)
                VALUES (@tenant,@company,@operation,@actor,'2026-01-01 00:00:00+00','2026-01-01 00:00:00+00',499);
            INSERT INTO saas.invoice (tenant_id,company_id,id,total) VALUES (@tenant,@company,@invoice,499);
            INSERT INTO saas.monthly_period (tenant_id,company_id,number,starts_at,ends_at,invoice_id)
                VALUES (@tenant,@company,0,'2026-01-01 00:00:00+00','2026-02-01 00:00:00+00',@invoice);
            INSERT INTO saas.monthly_cancellation (tenant_id,company_id,requested_by,cancelled_at,ends_at)
                VALUES (@tenant,@company,@actor,'2026-01-15 00:00:00+00','2026-02-01 00:00:00+00');
            """, owner))
        {
            seed.Parameters.AddWithValue("tenant", UpgradeTenant);
            seed.Parameters.AddWithValue("company", UpgradeCompany);
            seed.Parameters.AddWithValue("plan", SignupPlan.Essential);
            seed.Parameters.AddWithValue("operation", operation);
            seed.Parameters.AddWithValue("actor", Ids.New());
            seed.Parameters.AddWithValue("invoice", invoice);
            await seed.ExecuteNonQueryAsync();
        }
        await context.Database.MigrateAsync();
        await using (var verify = new NpgsqlCommand("""
            SELECT count(*) FROM saas.monthly_period p JOIN saas.monthly_cancellation x
                USING (tenant_id, company_id, operation_id)
            WHERE p.operation_id=@operation AND p.invoice_id=@invoice AND x.revision=0
            """, owner))
        {
            verify.Parameters.AddWithValue("operation", operation);
            verify.Parameters.AddWithValue("invoice", invoice);
            Assert.Equal(1L, await verify.ExecuteScalarAsync());
        }
        await context.Database.MigrateAsync();
        Assert.False(context.Database.HasPendingModelChanges());
        await Execute(owner, $"""
            GRANT USAGE ON SCHEMA saas, organization, inventory, audit TO {name};
            GRANT USAGE ON SCHEMA ledger TO {name};
            GRANT USAGE ON SCHEMA reporting TO {name};
            GRANT SELECT, INSERT ON reporting.report_version TO {name};
            GRANT SELECT, INSERT, UPDATE (revoked_at) ON reporting.report_share TO {name};
            GRANT EXECUTE ON FUNCTION reporting.owns_all_companies(uuid) TO {name};
            GRANT SELECT, INSERT ON ledger.period, ledger.late_sale_approval TO {name};
            GRANT USAGE ON SCHEMA identity TO {name};
            GRANT USAGE ON SCHEMA simulation TO {name};
            GRANT SELECT, INSERT ON simulation.document, simulation.document_event, simulation.return_document TO {name};
            GRANT UPDATE (status, revision, signed_xml, digest, protocol) ON simulation.document TO {name};
            GRANT USAGE ON SCHEMA tax TO {name};
            GRANT SELECT, INSERT ON tax.rule_version, tax.calculation_item TO {name};
            GRANT USAGE ON SCHEMA fiscal TO {name};
            GRANT SELECT, INSERT, UPDATE ON fiscal.issuer, fiscal.credential, fiscal.number_series TO {name};
            GRANT SELECT, INSERT ON fiscal.alert_record TO {name};
            GRANT SELECT, INSERT ON fiscal.reservation TO {name};
            GRANT SELECT, INSERT, UPDATE ON fiscal.invalidation TO {name};
            GRANT SELECT, INSERT, UPDATE ON fiscal.dispatch TO {name};
            GRANT USAGE ON SCHEMA service TO {name};
            GRANT SELECT, INSERT ON service.asset, service.asset_visit, service.evidence TO {name};
            GRANT SELECT, INSERT, UPDATE ON service.work_order TO {name};
            GRANT USAGE ON SCHEMA sales TO {name};
            GRANT SELECT, INSERT, UPDATE ON sales.sale, sales.cash_session TO {name};
            GRANT SELECT, INSERT ON sales.sale_return TO {name};
            GRANT USAGE ON SCHEMA finance TO {name};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA finance TO {name};
            REVOKE UPDATE ON finance.cash_entry, finance.ledger_pair FROM {name};
            GRANT USAGE ON SCHEMA purchasing TO {name};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA purchasing TO {name};
            GRANT USAGE ON SCHEMA catalog TO {name};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA catalog TO {name};
            REVOKE UPDATE ON catalog.change FROM {name};
            GRANT SELECT, INSERT, UPDATE ON inventory.balance, inventory.store_cost, inventory.lot, inventory.lot_balance, inventory.document TO {name};
            GRANT SELECT, INSERT ON inventory.movement TO {name};
            GRANT SELECT, INSERT, UPDATE ON identity.profile, identity.invitation, identity.mail_outbox TO {name};
            GRANT UPDATE ON identity.company_user, identity.store_user TO {name};
            GRANT SELECT, INSERT, UPDATE ON identity.account, identity.login_session TO {name};
            GRANT SELECT, INSERT ON identity.tenant_user, identity.company_user, identity.store_user, identity.registration TO {name};
            GRANT SELECT, INSERT ON saas.tenant, saas.subscription, saas.invoice, saas.payment, saas.seat_reservation TO {name};
            GRANT USAGE ON SCHEMA platform TO {name};
            GRANT SELECT, INSERT, UPDATE ON platform.account, platform.session TO {name};
            GRANT SELECT, INSERT ON platform.audit TO {name};
            GRANT SELECT, INSERT ON saas.business_trial, saas.monthly_contract, saas.monthly_cancellation, saas.monthly_restore, saas.monthly_period TO {name};
            GRANT SELECT, INSERT ON saas.refund_notice, saas.refund_dismissal TO {name};
            GRANT SELECT, INSERT ON saas.annual_seat_cycle, saas.seat_addon, saas.payment_refund, saas.refund_credit TO {name};
            GRANT EXECUTE ON FUNCTION saas.tenant_store_count(), saas.monthly_due(), saas.oldest_unpaid_monthly() TO {name};
            GRANT EXECUTE ON FUNCTION saas.additional_seats(date) TO {name};
            GRANT SELECT, INSERT ON saas.seat_claim TO {name};
            GRANT UPDATE (expires_at) ON saas.seat_reservation, saas.seat_claim TO {name};
            GRANT SELECT, INSERT, UPDATE ON organization.company, organization.store, inventory.warehouse TO {name};
            GRANT SELECT, INSERT ON audit.revision TO {name};
            """);
        foreach (var tenant in new[] { TenantId, SecondTenantId })
        {
            await using var tx = await owner.BeginTransactionAsync();
            await Execute(owner, $"SELECT set_config('app.tenant_id','{tenant}',true)");
            await Execute(owner, $"INSERT INTO saas.tenant (id,name) VALUES ('{tenant}','Demo')");
            await tx.CommitAsync();
        }
        cs.Username = name;
        cs.Password = password;
        cs.Pooling = true;
        cs.MaxPoolSize = 1;
        Connection = cs.ConnectionString;
        Source = NpgsqlDataSource.Create(cs.ConnectionString);
    }

    // Synthetic contract and clock fixtures in the disposable database only.
    /// <summary>Seeds billing terms needed by the integration fixture.</summary>
    internal async Task ProvisionTestPlan(Guid tenant, int users)
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = name, Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE saas.subscription SET plan_version_id=@plan, user_limit=@users WHERE tenant_id=@tenant", owner);
        cmd.Parameters.AddWithValue("plan", Ids.New());
        cmd.Parameters.AddWithValue("users", users);
        cmd.Parameters.AddWithValue("tenant", tenant);
        Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
    }

    /// <summary>Moves the monthly billing state to a controlled overdue boundary.</summary>
    internal async Task AgeMonthly(Guid tenant, Guid? operationId = null)
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = name, Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE saas.monthly_contract SET confirmed_at=confirmed_at-interval '42 days',
                starts_at=starts_at-interval '42 days' WHERE tenant_id=@tenant
                AND (@operation IS NULL OR operation_id=@operation);
            UPDATE saas.monthly_period p SET starts_at=c.starts_at,
                ends_at=((c.starts_at AT TIME ZONE 'America/Sao_Paulo') + interval '1 month') AT TIME ZONE 'America/Sao_Paulo'
            FROM saas.monthly_contract c WHERE p.tenant_id=c.tenant_id AND p.operation_id=c.operation_id
                AND p.tenant_id=@tenant AND (@operation IS NULL OR c.operation_id=@operation);
            """, owner);
        cmd.Parameters.AddWithValue("tenant", tenant);
        cmd.Parameters.Add("operation", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)operationId ?? DBNull.Value;
        Assert.Equal(2, await cmd.ExecuteNonQueryAsync());
    }

    /// <summary>Advances the fixture beyond a cancelled subscription's access window.</summary>
    internal async Task AdvanceCancelledPlan(Guid tenant)
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = name, Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE saas.business_trial SET started_at=started_at-interval '4 years', ends_at=ends_at-interval '4 years' WHERE tenant_id=@tenant;
            UPDATE saas.monthly_contract SET confirmed_at=confirmed_at-interval '4 years', starts_at=starts_at-interval '4 years' WHERE tenant_id=@tenant;
            UPDATE saas.monthly_cancellation SET cancelled_at=cancelled_at-interval '4 years', ends_at=ends_at-interval '4 years' WHERE tenant_id=@tenant;
            """, owner);
        cmd.Parameters.AddWithValue("tenant", tenant);
        Assert.Equal(3, await cmd.ExecuteNonQueryAsync());
    }

    /// <summary>Moves the trial end into the past for access tests.</summary>
    internal async Task ExpireTrial(Guid tenant, bool contracted = false)
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = name, Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            (contracted ? "UPDATE saas.monthly_contract SET confirmed_at=confirmed_at-interval '360 hours', starts_at=starts_at-interval '360 hours' WHERE tenant_id=@tenant;" : "") +
            "UPDATE saas.business_trial SET started_at=started_at-interval '360 hours', ends_at=ends_at-interval '360 hours' WHERE tenant_id=@tenant", owner);
        cmd.Parameters.AddWithValue("tenant", tenant);
        Assert.Equal(contracted ? 2 : 1, await cmd.ExecuteNonQueryAsync());
    }

    /// <summary>Probes the database guard against changes to historical rows.</summary>
    public async Task CheckImmutable(Guid movementId)
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = name, Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var tx = await owner.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand("UPDATE inventory.movement SET delta = 1 WHERE id = @id", owner);
        cmd.Parameters.AddWithValue("id", movementId);
        var failure = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("P0001", failure.SqlState);
    }

    /// <summary>Runs setup SQL against the isolated fixture database.</summary>
    private static async Task Execute(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Releases database resources and removes the disposable fixture.</summary>
    public async Task DisposeAsync()
    {
        if (Source != null) await Source.DisposeAsync();
        if (admin?.State != System.Data.ConnectionState.Open) return;
        try
        {
            await Execute(admin, $"DROP DATABASE IF EXISTS {name}");
            await Execute(admin, $"DROP ROLE IF EXISTS {name}");
        }
        finally { await admin.DisposeAsync(); }
    }
}

/// <summary>Exercises persistence boundaries against an isolated PostgreSQL fixture.</summary>
public sealed class FoundationTests(Database db) : IClassFixture<Database>
{
    /// <summary>Creates baseline rows used by isolation and audit checks.</summary>
    private Task<Guid> Seed(CompanyScope s, string document) =>
        db.Session.RunAsync(s, (ctx, _) =>
        {
            ctx.Add(new Company(s.TenantId, s.CompanyId, document, "Demo"));
            var store = new Store(s.TenantId, s.CompanyId, "Matriz");
            ctx.Add(store);
            ctx.Add(new Warehouse(s.TenantId, s.CompanyId, store.Id, "Principal"));
            return Task.FromResult(store.Id);
        });

    /// <summary>Checks row isolation through EF, direct SQL and pooled connection reuse.</summary>
    [Fact]
    public async Task RestrictsQueriesIncludingRawSqlAndReusedConnections()
    {
        var a = db.Scope(db.TenantId);
        var b = db.Scope(db.TenantId);
        var c = db.Scope(db.SecondTenantId);
        var ids = new[] { await Seed(a, "00000000001"), await Seed(b, "00000000002"), await Seed(c, "00000000003") };
        foreach (int i in new[] { 0, 1, 2, 0 })
        {
            var scope = new[] { a, b, c }[i];
            await db.Session.RunAsync(scope, async (ctx, ct) =>
            {
                Assert.Equal(scope.TenantId, (await ctx.Tenants.IgnoreQueryFilters().SingleAsync(ct)).Id);
                Assert.Equal(scope.CompanyId, (await ctx.Companies.IgnoreQueryFilters().SingleAsync(ct)).Id);
                Assert.Equal(ids[i], (await ctx.Stores.SingleAsync(ct)).Id);
                Assert.Equal(ids[i], (await ctx.Stores.IgnoreQueryFilters().SingleAsync(ct)).Id);
                Assert.Equal(ids[i], (await ctx.Warehouses.IgnoreQueryFilters().SingleAsync(ct)).StoreId);
                Assert.Equal(ids[i], await ctx.Database.SqlQuery<Guid>(
                    $"SELECT id AS \"Value\" FROM organization.store").SingleAsync(ct));
                return true;
            });
        }
        await using var cmd = db.Source.CreateCommand("SELECT count(*) FROM organization.store");
        Assert.Equal(0L, await cmd.ExecuteScalarAsync());
    }

    /// <summary>Verifies that business writes and their revision commit or roll back together.</summary>
    [Fact]
    public async Task WritesOneRevisionPerCommitAndRollsBackBoth()
    {
        var s = db.Scope(db.TenantId);
        await Seed(s, "00000000004");
        await Assert.ThrowsAsync<OperationCanceledException>(() => db.Session.RunAsync<int>(s, async (ctx, ct) =>
        {
            (await ctx.Stores.SingleAsync(ct)).Rename("Rollback");
            await ctx.SaveChangesAsync(ct);
            throw new OperationCanceledException();
        }));
        await db.Session.RunAsync(s, async (ctx, ct) =>
        {
            var store = await ctx.Stores.SingleAsync(ct);
            Assert.Equal("Matriz", store.Name);
            store.Rename("Filial");
            return true;
        });
        await db.Session.RunAsync(s, async (ctx, ct) =>
        {
            var rows = await ctx.Database.SqlQuery<int>(
                $"SELECT jsonb_array_length(changes) AS \"Value\" FROM audit.revision").ToListAsync(ct);
            Assert.Equal(new[] { 1, 3 }, rows.Order());
            Assert.Equal("Filial", (await ctx.Stores.SingleAsync(ct)).Name);
            return true;
        });
    }

    /// <summary>Checks both application and database rejection of cross-company writes.</summary>
    [Fact]
    public async Task RejectsForeignCompanyAtInterceptorAndAtDatabase()
    {
        var a = db.Scope(db.TenantId);
        var b = db.Scope(db.TenantId);
        var id = await Seed(b, "00000000005");
        await Seed(a, "00000000006");
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Session.RunAsync(a, (ctx, _) =>
        {
            ctx.Add(new Store(b.TenantId, b.CompanyId, "Other"));
            return Task.FromResult(true);
        }));
        var denied = await Assert.ThrowsAsync<PostgresException>(() => db.Session.RunAsync(a, (ctx, ct) =>
            ctx.Database.ExecuteSqlAsync($"""
                INSERT INTO organization.store (tenant_id,company_id,id,name)
                VALUES ({b.TenantId},{b.CompanyId},{Ids.New()},'Other')
                """, ct)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        var fk = await Assert.ThrowsAsync<DbUpdateException>(() => db.Session.RunAsync(a, (ctx, _) =>
        {
            ctx.Add(new Warehouse(a.TenantId, a.CompanyId, id, "Invalid"));
            return Task.FromResult(true);
        }));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ((PostgresException)fk.InnerException!).SqlState);
    }

    /// <summary>Checks denial when the database session has no scope.</summary>
    [Fact]
    public async Task MissingScopeCannotReadOrWrite()
    {
        var scope = db.Scope(db.TenantId);
        await Seed(scope, "00000000007");
        await Assert.ThrowsAsync<ArgumentException>(() => db.Session.RunAsync(
            scope with { CompanyId = Guid.Empty }, (_, _) => Task.FromResult(0)));
        await using var read = db.Source.CreateCommand("""
            SELECT (SELECT count(*) FROM saas.tenant) +
                   (SELECT count(*) FROM organization.company) +
                   (SELECT count(*) FROM organization.store) +
                   (SELECT count(*) FROM inventory.warehouse) +
                   (SELECT count(*) FROM audit.revision)
            """);
        Assert.Equal(0L, await read.ExecuteScalarAsync());
        await using var write = db.Source.CreateCommand("""
            INSERT INTO organization.store(tenant_id, company_id, id, name) VALUES ($1, $2, $3, 'Invalid')
            """);
        write.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = scope.TenantId });
        write.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = scope.CompanyId });
        write.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = Ids.New() });
        var denied = await Assert.ThrowsAsync<PostgresException>(() => write.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
    }

    /// <summary>Checks that warehouse migration publishes each pre-existing record once.</summary>
    [Fact]
    public async Task ExistingWarehousesAreUpgradedAndPublishedOnce()
    {
        var scope = new CompanyScope(db.UpgradeTenant, db.UpgradeCompany, Ids.New(), Ids.New());
        await db.Session.RunAsync(scope, async (ctx, ct) =>
        {
            var title = await ctx.Set<FinanceTitle>().SingleAsync(ct);
            Assert.Equal(db.UpgradeReceipt, title.Id);
            var part = await ctx.Set<Installment>().SingleAsync(ct);
            Assert.Equal(db.UpgradePart, part.Id);
            Assert.Equal(title.Id, part.TitleId);
            Assert.Equal(new DateOnly(2026, 12, 1), part.DueDate);
            Assert.Equal(100m, part.Remaining);
            Assert.Equal(100m, (await ctx.Set<LedgerPair>().SingleAsync(ct)).Amount);
            var sites = await ctx.Warehouses.OrderBy(x => x.Id).ToListAsync(ct);
            Assert.Equal(2, sites.Count);
            Assert.True(sites[0].IsDefault);
            Assert.False(sites[1].IsDefault);
            Assert.NotEqual(sites[0].Code, sites[1].Code);
            Assert.Equal(2, await ctx.Set<CatalogChange>().CountAsync(x => x.Entity == "warehouse", ct));
            return true;
        });
    }

    /// <summary>Checks row security enforcement across the foundation tables.</summary>
    [Fact]
    public async Task AllFoundationTablesEnforceRls()
    {
        await using var cmd = db.Source.CreateCommand("""
            SELECT count(*), bool_and(c.relrowsecurity AND c.relforcerowsecurity)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN ('saas','organization','inventory','audit') AND c.relkind = 'r'
            """);
        await using var rows = await cmd.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal(27L, rows.GetInt64(0));
        Assert.True(rows.GetBoolean(1));
    }
}
