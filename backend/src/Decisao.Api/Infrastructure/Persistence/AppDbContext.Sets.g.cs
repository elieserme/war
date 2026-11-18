// Generated from the Go API migrations: a DbSet per table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Persistence;

public sealed partial class AppDbContext
{
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<CustomUser> CustomUsers => Set<CustomUser>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserCompany> UserCompanies => Set<UserCompany>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<EmailOutbox> EmailOutboxs => Set<EmailOutbox>();
    public DbSet<CompanyDeletion> CompanyDeletions => Set<CompanyDeletion>();
    public DbSet<AuditRevision> AuditRevisions => Set<AuditRevision>();
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<MembershipRole> MembershipRoles => Set<MembershipRole>();
    public DbSet<MembershipStore> MembershipStores => Set<MembershipStore>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<BrandModel> BrandModels => Set<BrandModel>();
    public DbSet<Color> Colors => Set<Color>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<FinancialAccount> FinancialAccounts => Set<FinancialAccount>();
    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();
    public DbSet<PaymentTerm> PaymentTerms => Set<PaymentTerm>();
    public DbSet<FinancialCategory> FinancialCategories => Set<FinancialCategory>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<PartnerAddress> PartnerAddresses => Set<PartnerAddress>();
    public DbSet<PartnerContact> PartnerContacts => Set<PartnerContact>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockTransferItem> StockTransferItems => Set<StockTransferItem>();
    public DbSet<InventoryCount> InventoryCounts => Set<InventoryCount>();
    public DbSet<InventoryCountItem> InventoryCountItems => Set<InventoryCountItem>();
    public DbSet<CostCenter> CostCenters => Set<CostCenter>();
    public DbSet<FinancialTitle> FinancialTitles => Set<FinancialTitle>();
    public DbSet<FinancialInstallment> FinancialInstallments => Set<FinancialInstallment>();
    public DbSet<FinancialTransaction> FinancialTransactions => Set<FinancialTransaction>();
    public DbSet<FinancialTransfer> FinancialTransfers => Set<FinancialTransfer>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderItem> PurchaseOrderItems => Set<PurchaseOrderItem>();
    public DbSet<PurchaseReceipt> PurchaseReceipts => Set<PurchaseReceipt>();
    public DbSet<PurchaseReceiptItem> PurchaseReceiptItems => Set<PurchaseReceiptItem>();
    public DbSet<CashSession> CashSessions => Set<CashSession>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<SalesOrderItem> SalesOrderItems => Set<SalesOrderItem>();
    public DbSet<SalesOrderPayment> SalesOrderPayments => Set<SalesOrderPayment>();
    public DbSet<ServiceOrder> ServiceOrders => Set<ServiceOrder>();
    public DbSet<ServiceOrderEquipment> ServiceOrderEquipments => Set<ServiceOrderEquipment>();
    public DbSet<ServiceOrderItem> ServiceOrderItems => Set<ServiceOrderItem>();
    public DbSet<ServiceOrderStatusHistory> ServiceOrderStatusHistories => Set<ServiceOrderStatusHistory>();
    // The platform (the admin) and the billing
    public DbSet<PlatformAccount> PlatformAccounts => Set<PlatformAccount>();
    public DbSet<PlatformAudit> PlatformAudits => Set<PlatformAudit>();
    public DbSet<PlatformSession> PlatformSessions => Set<PlatformSession>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<PaymentEvent> PaymentEvents => Set<PaymentEvent>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<CompanyCredit> CompanyCredits => Set<CompanyCredit>();
    public DbSet<InvoiceRefund> InvoiceRefunds => Set<InvoiceRefund>();
}
