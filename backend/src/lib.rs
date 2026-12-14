pub mod catalog;
pub mod core;
pub mod routes;

use std::sync::{Arc, atomic::AtomicBool};

use tokio::sync::Semaphore;

use axum::{
    Router,
    extract::{DefaultBodyLimit, Request, State},
    http::{HeaderName, HeaderValue, Method, header},
    middleware::{self, Next},
    response::Response,
    routing::get,
};
use bytes::Bytes;
use sqlx::PgPool;
use tower_http::{
    CompressionLevel,
    compression::{
        CompressionLayer,
        predicate::{DefaultPredicate, NotForContentType, Predicate, SizeAbove},
    },
    cors::{AllowOrigin, CorsLayer},
    trace::{DefaultMakeSpan, DefaultOnRequest, DefaultOnResponse, TraceLayer},
};
use tracing::Level;
use utoipa::{
    Modify, OpenApi,
    openapi::security::{HttpAuthScheme, HttpBuilder, SecurityScheme},
};
use utoipa_scalar::{Scalar, Servable};

use crate::catalog::{enums::EnumOption, service_codes::ServiceCode};
use crate::core::{
    audit::RevisionView,
    auth::AccessCache,
    company_settings::CompanySettings,
    config::Settings,
    crypto::{Passwords, Sealer},
    error::{ProblemBody, request_id_middleware},
    jwt::JwtService,
    mail::Mailer,
    storage::Images,
};
use crate::routes::{
    auth::{
        AcceptInvitationRequest, AuthResponse, ChangePasswordRequest, CompanyOptionView,
        CompanyView, MeResponse, PublicInvitationView, RecoverPasswordRequest, RefreshRequest,
        ResetPasswordRequest, SessionView, SigninRequest, SignoutRequest, SignupAddressInput,
        SignupCompanyInput, SignupRequest, SignupUserInput, SwitchTenantRequest, UpdateMeRequest,
        UserView,
        company::{
            CompanyDetailView, UpdateCompanyRequest, UpdateCompanySettingsRequest,
            VerifyApprovalRequest, VerifyApprovalResponse,
        },
        mfa::{
            MfaCodeRequest, MfaSetupResponse, MfaStatusResponse, MfaVerifyRequest,
            RecoveryCodesResponse,
        },
    },
    billing::{
        ChangePlanInput, CheckoutView, ConfirmPaymentInput, PayInvoiceInput, PayInvoiceResponse,
        WebhookAck,
        mercadopago::{PaymentResultView, PixInfoView},
        service::{
            InvoicePlanRef, InvoiceRefundView, InvoiceView, PlanView, SubscriptionView, UsageView,
        },
    },
    contact::{
        ContactDetail, ContactReplyRequest, ContactReplyView, ContactSummary, SubmitContactRequest,
        SubmitContactResponse,
    },
    contracts::{
        ContractFieldView, ContractTemplateDefaultView, ContractTemplateInput,
        ContractTemplateView, FilledContractView,
    },
    dashboard::{
        DashboardAccountView, DashboardSalesView, DashboardSummaryResponse, DueSummaryView,
        SalesChartPointView, SalesFiguresView, ServiceOrderCountView, TopProductView,
    },
    fiscal::{
        EmailFiscalDocInput, FiscalDocumentView, FiscalEventView, FiscalSettingsInput,
        NFeSettingsInput, NFSeSettingsInput, PlatformFiscalDocumentView,
        PlatformFiscalSettingsView, PrefectureCredentialsInput,
    },
    platform::{
        admin::{
            CompanyMemberSummaryView, CompanyPartnerRef, CreatePlatformAccountInput,
            PlatformAuditView, PlatformCompanyView, PlatformUserView, ReasonInput,
            UpdatePlatformAccountInput, UserCompanySummaryView,
        },
        commerce::{
            ChangeDueDateInput, CreatePayoutInput, ExtendTrialInput, GrantCreditInput,
            MarkPaidInput, PartnerCommissionView, PartnerCompanyItemView, PartnerPayoutView,
            PlatformPartnerInput, PlatformPartnerView, PlatformPlanInput, RefundInvoiceInput,
            SetCompanyPartnerInput, SetCompanyPlanInput, SetDiscountInput,
        },
        session::{
            PlatformAccountView, PlatformAuthResponse, PlatformChangePasswordInput,
            PlatformRefreshInput, PlatformSigninInput, PlatformSigninResponse, PlatformVerifyInput,
        },
    },
    support::{SupportAttachmentView, SupportMessageView, SupportTicketView, SupportUserRef},
    reports::{
        ReportCatalogEntryView, ReportColumnView, ReportJsonResponse, ReportParamView,
    },
    serviceorders::{
        ApprovalInput, AssignOrderInput, BoardCardView, BoardColumnView, CompleteServiceOrderInput,
        DeliverServiceOrderInput, MoveStatusInput, ReplaceEquipmentsInput, ReplaceItemsInput,
        ServiceOrderEquipmentInput, ServiceOrderEquipmentView, ServiceOrderInput,
        ServiceOrderItemInput, ServiceOrderItemView, ServiceOrderPrintView,
        ServiceOrderStatusHistoryView, ServiceOrderView,
        attachments::AttachmentView,
        questions::{
            ServiceOrderAnswerInput, ServiceOrderAnswerView, ServiceOrderQuestionInput,
            ServiceOrderQuestionView,
        },
    },
    syncer::{
        SyncChangeItem, SyncChangesResponse,
        devices::{SyncDeviceInput, SyncDeviceView},
        hub::ChangeHub,
    },
    finance::{
        accounts::{
            AccountStatementView, CostCenterInput, CostCenterView, FinancialAccountInput,
            FinancialAccountView, FinancialCategoryInput, FinancialCategoryTreeNode,
            FinancialCategoryView, FinancialTransferInput, FinancialTransferView,
        },
        service::{TitleInstallmentView, TitleView, TransactionView},
        titles::{
            CancelReasonInput, InstallmentAgendaView, ReverseTransactionInput, SettleBatchInput,
            SettleBatchItemInput, SettleInput, TitleInput, TitleInstallmentInput, TitleRepeatInput,
            TransactionCreateInput,
        },
    },
    health::{HealthCache, HealthCheckItem, HealthResponse},
    purchases::{
        CancelOrderInput, PurchaseOrderInput, PurchaseOrderItemInput, PurchaseOrderItemView,
        PurchaseOrderPrintView, PurchaseOrderView, PurchaseReceiptInput, PurchaseReceiptItemInput,
        PurchaseReceiptItemView, PurchaseReceiptView,
    },
    registers::{
        basic::{
            BrandModelInput, BrandModelView, BrandRequest, BrandView, ColorRequest, ColorView,
            StoreRequest, StoreView, UnitRequest, UnitView, WarehouseRequest, WarehouseRow,
        },
        catalog::{
            CategoryRequest, CategoryTreeNode, CategoryView, PaymentMethodRequest,
            PaymentMethodView, PaymentTermInstallmentInput, PaymentTermRequest, PaymentTermView,
        },
        partners::{
            PartnerAddressInput, PartnerAddressView, PartnerContactInput, PartnerContactView,
            PartnerRequest, PartnerSummaryView, PartnerView,
        },
        products::{
            BulkPriceRequest, BulkPriceResponse, OrderProductImagesRequest, ProductImageView,
            ProductRequest, ProductView,
        },
    },
    sales::{
        cash::{
            CashMoveInput, CashSessionSummaryView, CashSessionView, CashSummaryMethodView,
            CloseCashSessionInput, OpenCashSessionInput, PendingDeviceView,
        },
        orders::{
            CancelSalesOrderInput, CompleteOrderInput, SalesOrderInput, SalesOrderItemInput,
            SalesOrderItemView, SalesOrderPaymentInput, SalesOrderPaymentView,
            SalesOrderPrintPaymentView, SalesOrderPrintView, SalesOrderView,
        },
        print::PrintPartyView,
    },
    stock::{
        AdjustmentItemInput, StockAdjustmentRequest, StockAdjustmentResponse, StockBalanceView,
        StockMovementView,
        documents::{
            CountItemsRequest, CountLineInput, InventoryItemInput, InventoryItemView,
            InventoryRequest, InventoryView, TransferItemInput, TransferItemView, TransferRequest,
            TransferView,
        },
    },
    users::{
        CreateInvitationRequest, InvitationView, MemberRoleView, MemberUserSummary, MembershipView,
        RoleRef, UpdateMemberRequest,
        roles::{PermissionItem, PermissionModuleGroup, RoleRequest, RoleView},
    },
    utils::{CepAddressResponse, Lookups},
};

/// Shared application state injected into every Axum handler.
pub struct AppState {
    pub settings: Settings,
    pub db: PgPool,
    pub jwt: JwtService,
    pub passwords: Passwords,
    pub sealer: Sealer,
    pub access_cache: Arc<AccessCache>,
    pub images: Images,
    pub mailer: Mailer,
    pub lookups: Lookups,
    pub health_cache: HealthCache,
    pub change_hub: Arc<ChangeHub>,
    pub report_permits: Arc<Semaphore>,
    pub draining: AtomicBool,
}

struct SecurityAddon;

impl Modify for SecurityAddon {
    fn modify(&self, openapi: &mut utoipa::openapi::OpenApi) {
        if let Some(components) = openapi.components.as_mut() {
            components.add_security_scheme(
                "Bearer",
                SecurityScheme::Http(
                    HttpBuilder::new()
                        .scheme(HttpAuthScheme::Bearer)
                        .bearer_format("JWT")
                        .build(),
                ),
            );
            components.add_security_scheme(
                "bearerAuth",
                SecurityScheme::Http(
                    HttpBuilder::new()
                        .scheme(HttpAuthScheme::Bearer)
                        .bearer_format("JWT")
                        .build(),
                ),
            );
            components.add_security_scheme(
                "platformAuth",
                SecurityScheme::Http(
                    HttpBuilder::new()
                        .scheme(HttpAuthScheme::Bearer)
                        .bearer_format("JWT")
                        .build(),
                ),
            );
        }
    }
}

#[derive(OpenApi)]
#[openapi(
    info(
        title = "Decisão ERP API",
        version = "1.0.0",
        description = "API REST multi-tenant do Decisão ERP (Rust / Axum)."
    ),
    modifiers(&SecurityAddon),
    paths(
        // Health
        routes::health::full_health,
        routes::health::live_health,
        routes::health::ready_health,
        // Auth & Company
        routes::auth::signup,
        routes::auth::signin,
        routes::auth::refresh,
        routes::auth::signout,
        routes::auth::recover_password,
        routes::auth::reset_password,
        routes::auth::change_password,
        routes::auth::company::verify_approval,
        routes::auth::me,
        routes::auth::update_me,
        routes::auth::put_avatar,
        routes::auth::delete_avatar,
        routes::auth::switch_tenant,
        routes::auth::list_sessions,
        routes::auth::end_session,
        routes::auth::mfa::mfa_verify,
        routes::auth::mfa::mfa_status,
        routes::auth::mfa::mfa_setup,
        routes::auth::mfa::mfa_enable,
        routes::auth::mfa::mfa_disable,
        routes::auth::mfa::mfa_recovery_codes,
        routes::auth::get_invitation,
        routes::auth::accept_invitation,
        routes::auth::company::get_company,
        routes::auth::company::put_company,
        routes::auth::company::put_logo,
        routes::auth::company::delete_logo,
        routes::auth::company::get_settings,
        routes::auth::company::put_settings,
        // Users & Roles
        routes::users::list_users,
        routes::users::get_user,
        routes::users::update_user,
        routes::users::user_revisions,
        routes::users::reset_member_mfa,
        routes::users::list_invitations,
        routes::users::create_invitation,
        routes::users::resend_invitation,
        routes::users::revoke_invitation,
        routes::users::roles::list_roles,
        routes::users::roles::get_role,
        routes::users::roles::create_role,
        routes::users::roles::update_role,
        routes::users::roles::delete_role,
        routes::users::roles::trash_roles,
        routes::users::roles::restore_role,
        routes::users::roles::role_revisions,
        routes::users::roles::list_permissions,
        // Registers
        routes::registers::basic::list_stores,
        routes::registers::basic::get_store,
        routes::registers::basic::create_store,
        routes::registers::basic::update_store,
        routes::registers::basic::delete_store,
        routes::registers::basic::trash_stores,
        routes::registers::basic::restore_store,
        routes::registers::basic::store_revisions,
        routes::registers::basic::put_store_image,
        routes::registers::basic::delete_store_image,
        routes::registers::basic::list_units,
        routes::registers::basic::get_unit,
        routes::registers::basic::create_unit,
        routes::registers::basic::update_unit,
        routes::registers::basic::delete_unit,
        routes::registers::basic::trash_units,
        routes::registers::basic::restore_unit,
        routes::registers::basic::unit_revisions,
        routes::registers::basic::list_brands,
        routes::registers::basic::get_brand,
        routes::registers::basic::create_brand,
        routes::registers::basic::update_brand,
        routes::registers::basic::delete_brand,
        routes::registers::basic::trash_brands,
        routes::registers::basic::restore_brand,
        routes::registers::basic::brand_revisions,
        routes::registers::basic::list_colors,
        routes::registers::basic::get_color,
        routes::registers::basic::create_color,
        routes::registers::basic::update_color,
        routes::registers::basic::delete_color,
        routes::registers::basic::trash_colors,
        routes::registers::basic::restore_color,
        routes::registers::basic::color_revisions,
        routes::registers::basic::list_warehouses,
        routes::registers::basic::get_warehouse,
        routes::registers::basic::create_warehouse,
        routes::registers::basic::update_warehouse,
        routes::registers::basic::delete_warehouse,
        routes::registers::basic::trash_warehouses,
        routes::registers::basic::restore_warehouse,
        routes::registers::basic::warehouse_revisions,
        routes::registers::catalog::category_tree,
        routes::registers::catalog::list_categories,
        routes::registers::catalog::get_category,
        routes::registers::catalog::create_category,
        routes::registers::catalog::update_category,
        routes::registers::catalog::delete_category,
        routes::registers::catalog::trash_categories,
        routes::registers::catalog::restore_category,
        routes::registers::catalog::category_revisions,
        routes::registers::catalog::put_category_image,
        routes::registers::catalog::delete_category_image,
        routes::registers::catalog::list_payment_methods,
        routes::registers::catalog::get_payment_method,
        routes::registers::catalog::create_payment_method,
        routes::registers::catalog::update_payment_method,
        routes::registers::catalog::delete_payment_method,
        routes::registers::catalog::trash_payment_methods,
        routes::registers::catalog::restore_payment_method,
        routes::registers::catalog::payment_method_revisions,
        routes::registers::catalog::list_payment_terms,
        routes::registers::catalog::get_payment_term,
        routes::registers::catalog::create_payment_term,
        routes::registers::catalog::update_payment_term,
        routes::registers::catalog::delete_payment_term,
        routes::registers::catalog::trash_payment_terms,
        routes::registers::catalog::restore_payment_term,
        routes::registers::catalog::payment_term_revisions,
        routes::registers::products::list_products,
        routes::registers::products::lookup_product,
        routes::registers::products::get_product,
        routes::registers::products::create_product,
        routes::registers::products::update_product,
        routes::registers::products::delete_product,
        routes::registers::products::trash_products,
        routes::registers::products::restore_product,
        routes::registers::products::product_revisions,
        routes::registers::products::put_product_image,
        routes::registers::products::delete_product_image,
        routes::registers::products::list_product_images,
        routes::registers::products::add_product_image,
        routes::registers::products::order_product_images,
        routes::registers::products::remove_product_image,
        routes::registers::products::bulk_price,
        routes::registers::partners::list_partners,
        routes::registers::partners::lookup_partner,
        routes::registers::partners::get_partner,
        routes::registers::partners::create_partner,
        routes::registers::partners::update_partner,
        routes::registers::partners::delete_partner,
        routes::registers::partners::trash_partners,
        routes::registers::partners::restore_partner,
        routes::registers::partners::partner_revisions,
        routes::registers::partners::partner_summary,
        // Stock
        routes::stock::list_balances,
        routes::stock::list_movements,
        routes::stock::create_adjustment,
        routes::stock::reverse_movement,
        routes::stock::product_stock,
        routes::stock::product_movements,
        routes::stock::documents::list_transfers,
        routes::stock::documents::get_transfer,
        routes::stock::documents::create_transfer,
        routes::stock::documents::update_transfer,
        routes::stock::documents::delete_transfer,
        routes::stock::documents::complete_transfer,
        routes::stock::documents::cancel_transfer,
        routes::stock::documents::trash_transfers,
        routes::stock::documents::transfer_revisions,
        routes::stock::documents::list_inventories,
        routes::stock::documents::get_inventory,
        routes::stock::documents::create_inventory,
        routes::stock::documents::update_inventory,
        routes::stock::documents::delete_inventory,
        routes::stock::documents::start_inventory,
        routes::stock::documents::count_inventory_items,
        routes::stock::documents::close_inventory,
        routes::stock::documents::cancel_inventory,
        routes::stock::documents::trash_inventories,
        routes::stock::documents::inventory_revisions,
        // Finance
        routes::finance::accounts::list_cost_centers,
        routes::finance::accounts::get_cost_center,
        routes::finance::accounts::create_cost_center,
        routes::finance::accounts::update_cost_center,
        routes::finance::accounts::delete_cost_center,
        routes::finance::accounts::trash_cost_centers,
        routes::finance::accounts::restore_cost_center,
        routes::finance::accounts::revisions_cost_center,
        routes::finance::accounts::list_accounts,
        routes::finance::accounts::get_account,
        routes::finance::accounts::create_account,
        routes::finance::accounts::update_account,
        routes::finance::accounts::delete_account,
        routes::finance::accounts::account_statement,
        routes::finance::accounts::trash_accounts,
        routes::finance::accounts::restore_account,
        routes::finance::accounts::revisions_account,
        routes::finance::accounts::list_categories,
        routes::finance::accounts::category_tree,
        routes::finance::accounts::get_category,
        routes::finance::accounts::create_category,
        routes::finance::accounts::update_category,
        routes::finance::accounts::delete_category,
        routes::finance::accounts::trash_categories,
        routes::finance::accounts::restore_category,
        routes::finance::accounts::revisions_category,
        routes::finance::accounts::list_transfers,
        routes::finance::accounts::get_transfer,
        routes::finance::accounts::create_transfer,
        routes::finance::accounts::update_transfer,
        routes::finance::accounts::delete_transfer,
        routes::finance::accounts::trash_transfers,
        routes::finance::accounts::revisions_transfer,
        routes::finance::titles::list_titles,
        routes::finance::titles::get_title,
        routes::finance::titles::create_title,
        routes::finance::titles::update_title,
        routes::finance::titles::delete_title,
        routes::finance::titles::cancel_title,
        routes::finance::titles::trash_titles,
        routes::finance::titles::revisions_title,
        routes::finance::titles::list_installments,
        routes::finance::titles::get_installment,
        routes::finance::titles::settle_installment,
        routes::finance::titles::settle_installments_batch,
        routes::finance::titles::list_transactions,
        routes::finance::titles::get_transaction,
        routes::finance::titles::create_transaction,
        routes::finance::titles::reverse_transaction_handler,
        // Purchases
        routes::purchases::list_orders,
        routes::purchases::get_order,
        routes::purchases::create_order,
        routes::purchases::update_order,
        routes::purchases::delete_order,
        routes::purchases::send_order,
        routes::purchases::cancel_order,
        routes::purchases::receive_order,
        routes::purchases::print_order,
        routes::purchases::trash_orders,
        routes::purchases::revisions_order,
        routes::purchases::list_receipts,
        routes::purchases::get_receipt,
        routes::purchases::create_receipt,
        routes::purchases::update_receipt,
        routes::purchases::delete_receipt,
        routes::purchases::confirm_receipt,
        routes::purchases::cancel_receipt,
        routes::purchases::trash_receipts,
        routes::purchases::revisions_receipt,
        // Sales & Cash Sessions
        routes::sales::orders::list_orders,
        routes::sales::orders::get_order,
        routes::sales::orders::calculate_order,
        routes::sales::orders::create_order,
        routes::sales::orders::update_order,
        routes::sales::orders::delete_order,
        routes::sales::orders::quote_order,
        routes::sales::orders::confirm_order,
        routes::sales::orders::complete_order,
        routes::sales::orders::cancel_order,
        routes::sales::orders::review_order,
        routes::sales::orders::duplicate_order,
        routes::sales::orders::print_order,
        routes::sales::orders::trash_orders,
        routes::sales::orders::revisions_order,
        routes::sales::cash::list_sessions,
        routes::sales::cash::current_session,
        routes::sales::cash::get_session,
        routes::sales::cash::open_session,
        routes::sales::cash::withdrawal_session,
        routes::sales::cash::supply_session,
        routes::sales::cash::session_summary,
        routes::sales::cash::close_session,
        // Contract Templates
        routes::contracts::list_defaults,
        routes::contracts::list_templates,
        routes::contracts::get_template,
        routes::contracts::create_template,
        routes::contracts::update_template,
        routes::contracts::delete_template,
        routes::contracts::trash_templates,
        routes::contracts::restore_template,
        routes::contracts::revisions_template,
        // Service Orders & Questions
        routes::serviceorders::list_orders,
        routes::serviceorders::get_order,
        routes::serviceorders::create_order,
        routes::serviceorders::update_order,
        routes::serviceorders::delete_order,
        routes::serviceorders::trash_orders,
        routes::serviceorders::restore_order,
        routes::serviceorders::order_revisions,
        routes::serviceorders::replace_items,
        routes::serviceorders::replace_equipments,
        routes::serviceorders::assign_order,
        routes::serviceorders::move_status,
        routes::serviceorders::approve_order,
        routes::serviceorders::complete_order,
        routes::serviceorders::deliver_order,
        routes::serviceorders::cancel_order,
        routes::serviceorders::upload_signature,
        routes::serviceorders::board_orders,
        routes::serviceorders::print_order,
        routes::serviceorders::attachments::list_attachments,
        routes::serviceorders::attachments::add_attachment,
        routes::serviceorders::attachments::remove_attachment,
        routes::serviceorders::questions::list_questions,
        routes::serviceorders::questions::get_question,
        routes::serviceorders::questions::create_question,
        routes::serviceorders::questions::update_question,
        routes::serviceorders::questions::delete_question,
        routes::serviceorders::questions::trash_questions,
        routes::serviceorders::questions::restore_question,
        routes::serviceorders::questions::question_revisions,
        // Sync & Devices
        routes::syncer::sync_changes,
        routes::syncer::sync_events,
        routes::syncer::devices::put_device,
        routes::syncer::devices::list_devices,
        routes::syncer::devices::get_device,
        routes::syncer::devices::delete_device,
        // Dashboard & Reports
        routes::dashboard::dashboard_summary,
        routes::dashboard::dashboard_sales_chart,
        routes::reports::list_reports,
        routes::reports::emit_report,
        // Billing & Mercado Pago
        routes::billing::get_subscription,
        routes::billing::list_public_plans,
        routes::billing::change_plan,
        routes::billing::list_invoices,
        routes::billing::get_invoice,
        routes::billing::checkout_invoice,
        routes::billing::pay_invoice,
        routes::billing::confirm_invoice,
        routes::billing::mercadopago_webhook,
        // Platform Admin, Commerce & Partner Portal
        routes::platform::session::platform_signin,
        routes::platform::session::platform_verify,
        routes::platform::session::platform_refresh,
        routes::platform::session::platform_signout,
        routes::platform::session::platform_me,
        routes::platform::session::platform_change_password,
        routes::platform::admin::list_accounts,
        routes::platform::admin::create_account,
        routes::platform::admin::update_account,
        routes::platform::admin::block_account,
        routes::platform::admin::unblock_account,
        routes::platform::admin::reset_account_mfa,
        routes::platform::admin::list_companies,
        routes::platform::admin::get_company,
        routes::platform::admin::block_company,
        routes::platform::admin::unblock_company,
        routes::platform::admin::list_users,
        routes::platform::admin::get_user,
        routes::platform::admin::block_user,
        routes::platform::admin::unblock_user,
        routes::platform::admin::signout_user,
        routes::platform::admin::reset_user_mfa,
        routes::platform::admin::list_audit,
        routes::platform::commerce::list_plans,
        routes::platform::commerce::create_plan,
        routes::platform::commerce::update_plan,
        routes::platform::commerce::set_company_plan,
        routes::platform::commerce::extend_company_trial,
        routes::platform::commerce::set_company_discount,
        routes::platform::commerce::grant_credit,
        routes::platform::commerce::set_company_partner,
        routes::platform::commerce::list_platform_invoices,
        routes::platform::commerce::get_platform_invoice,
        routes::platform::commerce::refund_platform_invoice,
        routes::platform::commerce::mark_paid_platform_invoice,
        routes::platform::commerce::change_invoice_due_date,
        routes::platform::commerce::list_partners,
        routes::platform::commerce::get_partner,
        routes::platform::commerce::create_partner,
        routes::platform::commerce::update_partner,
        routes::platform::commerce::operator_partner_companies,
        routes::platform::commerce::operator_partner_commissions,
        routes::platform::commerce::operator_partner_payouts,
        routes::platform::commerce::create_partner_payout,
        routes::platform::commerce::partner_me,
        routes::platform::commerce::my_partner_companies,
        routes::platform::commerce::my_partner_commissions,
        routes::platform::commerce::my_partner_payouts,
        routes::platform::commerce::platform_dashboard,
        routes::platform::commerce::platform_report,
        // Support Tickets
        routes::support::list_company_tickets,
        routes::support::get_company_ticket,
        routes::support::open_company_ticket,
        routes::support::reply_company_ticket,
        routes::support::list_platform_tickets,
        routes::support::get_platform_ticket,
        routes::support::open_platform_ticket,
        routes::support::reply_platform_ticket,
        routes::support::close_platform_ticket,
        // Fiscal (local settings & stored documents, no ACBr API)
        routes::fiscal::get_fiscal_settings,
        routes::fiscal::put_fiscal_settings,
        routes::fiscal::put_prefecture_credentials,
        routes::fiscal::list_fiscal_documents,
        routes::fiscal::get_fiscal_document,
        routes::fiscal::get_fiscal_document_pdf,
        routes::fiscal::get_fiscal_document_xml,
        routes::fiscal::email_fiscal_document,
        routes::fiscal::list_fiscal_events,
        routes::fiscal::get_fiscal_event,
        routes::fiscal::get_platform_fiscal_settings,
        routes::fiscal::put_platform_fiscal_settings,
        routes::fiscal::list_platform_fiscal_documents,
        routes::fiscal::get_platform_fiscal_document,
        routes::fiscal::get_platform_fiscal_document_pdf,
        routes::fiscal::get_platform_fiscal_document_xml,
        routes::fiscal::get_invoice_nfse_pdf,
        routes::fiscal::get_invoice_nfse_xml,
        // Utils & Contact
        routes::utils::lookup_cep,
        routes::utils::lookup_cnpj,
        routes::utils::lookup_cities,
        routes::utils::lookup_banks,
        routes::utils::list_service_codes,
        routes::utils::get_service_code,
        routes::utils::get_enums,
        routes::contact::submit_contact,
        routes::contact::list_contacts,
        routes::contact::get_contact,
        routes::contact::reply_contact,
        routes::contact::close_contact,
        routes::contact::reopen_contact,
    ),
    components(schemas(
        ProblemBody,
        RevisionView,
        CompanySettings,
        HealthResponse,
        HealthCheckItem,
        EnumOption,
        ServiceCode,
        CepAddressResponse,
        SubmitContactRequest,
        SubmitContactResponse,
        ContactReplyRequest,
        ContactSummary,
        ContactReplyView,
        ContactDetail,
        SignupUserInput,
        SignupAddressInput,
        SignupCompanyInput,
        SignupRequest,
        SigninRequest,
        RefreshRequest,
        SignoutRequest,
        SwitchTenantRequest,
        ChangePasswordRequest,
        RecoverPasswordRequest,
        ResetPasswordRequest,
        UpdateMeRequest,
        AcceptInvitationRequest,
        UserView,
        CompanyView,
        CompanyOptionView,
        AuthResponse,
        MeResponse,
        SessionView,
        PublicInvitationView,
        MfaVerifyRequest,
        MfaStatusResponse,
        MfaSetupResponse,
        MfaCodeRequest,
        RecoveryCodesResponse,
        CompanyDetailView,
        UpdateCompanyRequest,
        UpdateCompanySettingsRequest,
        VerifyApprovalRequest,
        VerifyApprovalResponse,
        RoleRef,
        MemberUserSummary,
        MemberRoleView,
        MembershipView,
        UpdateMemberRequest,
        InvitationView,
        CreateInvitationRequest,
        RoleView,
        RoleRequest,
        PermissionItem,
        PermissionModuleGroup,
        StoreView,
        StoreRequest,
        UnitView,
        UnitRequest,
        BrandModelView,
        BrandView,
        BrandModelInput,
        BrandRequest,
        ColorView,
        ColorRequest,
        WarehouseRow,
        WarehouseRequest,
        CategoryView,
        CategoryTreeNode,
        CategoryRequest,
        PaymentMethodView,
        PaymentMethodRequest,
        PaymentTermView,
        PaymentTermInstallmentInput,
        PaymentTermRequest,
        ProductView,
        ProductRequest,
        ProductImageView,
        OrderProductImagesRequest,
        BulkPriceRequest,
        BulkPriceResponse,
        PartnerAddressView,
        PartnerContactView,
        PartnerView,
        PartnerAddressInput,
        PartnerContactInput,
        PartnerRequest,
        PartnerSummaryView,
        StockBalanceView,
        StockMovementView,
        AdjustmentItemInput,
        StockAdjustmentRequest,
        StockAdjustmentResponse,
        TransferItemView,
        TransferView,
        TransferItemInput,
        TransferRequest,
        InventoryItemView,
        InventoryView,
        InventoryItemInput,
        InventoryRequest,
        CountLineInput,
        CountItemsRequest,
        CostCenterView,
        CostCenterInput,
        FinancialAccountView,
        FinancialAccountInput,
        AccountStatementView,
        FinancialCategoryView,
        FinancialCategoryTreeNode,
        FinancialCategoryInput,
        FinancialTransferView,
        FinancialTransferInput,
        TransactionView,
        TitleInstallmentView,
        TitleView,
        TitleInstallmentInput,
        TitleRepeatInput,
        TitleInput,
        CancelReasonInput,
        InstallmentAgendaView,
        SettleInput,
        SettleBatchItemInput,
        SettleBatchInput,
        TransactionCreateInput,
        ReverseTransactionInput,
        PrintPartyView,
        PurchaseOrderItemView,
        PurchaseOrderView,
        PurchaseOrderItemInput,
        PurchaseOrderInput,
        CancelOrderInput,
        PurchaseOrderPrintView,
        PurchaseReceiptItemView,
        PurchaseReceiptView,
        PurchaseReceiptItemInput,
        PurchaseReceiptInput,
        SalesOrderItemView,
        SalesOrderPaymentView,
        SalesOrderView,
        SalesOrderItemInput,
        SalesOrderPaymentInput,
        SalesOrderInput,
        CompleteOrderInput,
        CancelSalesOrderInput,
        SalesOrderPrintPaymentView,
        SalesOrderPrintView,
        CashSessionView,
        OpenCashSessionInput,
        CashMoveInput,
        CloseCashSessionInput,
        CashSummaryMethodView,
        PendingDeviceView,
        CashSessionSummaryView,
        ContractFieldView,
        ContractTemplateDefaultView,
        ContractTemplateView,
        ContractTemplateInput,
        FilledContractView,
        ServiceOrderQuestionView,
        ServiceOrderQuestionInput,
        ServiceOrderAnswerInput,
        ServiceOrderAnswerView,
        AttachmentView,
        ServiceOrderEquipmentView,
        ServiceOrderEquipmentInput,
        ServiceOrderItemView,
        ServiceOrderItemInput,
        ServiceOrderStatusHistoryView,
        ServiceOrderView,
        ServiceOrderInput,
        ReplaceItemsInput,
        ReplaceEquipmentsInput,
        AssignOrderInput,
        MoveStatusInput,
        ApprovalInput,
        CompleteServiceOrderInput,
        DeliverServiceOrderInput,
        BoardCardView,
        BoardColumnView,
        ServiceOrderPrintView,
        SyncDeviceView,
        SyncDeviceInput,
        SyncChangeItem,
        SyncChangesResponse,
        SalesFiguresView,
        DashboardSalesView,
        ServiceOrderCountView,
        DueSummaryView,
        DashboardAccountView,
        TopProductView,
        DashboardSummaryResponse,
        SalesChartPointView,
        ReportColumnView,
        ReportParamView,
        ReportCatalogEntryView,
        ReportJsonResponse,
        // Billing
        PlanView,
        InvoicePlanRef,
        InvoiceRefundView,
        InvoiceView,
        UsageView,
        SubscriptionView,
        PixInfoView,
        PaymentResultView,
        ChangePlanInput,
        PayInvoiceInput,
        ConfirmPaymentInput,
        CheckoutView,
        PayInvoiceResponse,
        WebhookAck,
        // Platform
        PlatformAccountView,
        PlatformSigninInput,
        PlatformSigninResponse,
        PlatformVerifyInput,
        PlatformAuthResponse,
        PlatformRefreshInput,
        PlatformChangePasswordInput,
        ReasonInput,
        CreatePlatformAccountInput,
        UpdatePlatformAccountInput,
        CompanyPartnerRef,
        PlatformCompanyView,
        CompanyMemberSummaryView,
        PlatformUserView,
        UserCompanySummaryView,
        PlatformAuditView,
        PlatformPlanInput,
        SetCompanyPlanInput,
        ExtendTrialInput,
        SetDiscountInput,
        GrantCreditInput,
        RefundInvoiceInput,
        MarkPaidInput,
        ChangeDueDateInput,
        PlatformPartnerView,
        PlatformPartnerInput,
        SetCompanyPartnerInput,
        CreatePayoutInput,
        PartnerCommissionView,
        PartnerPayoutView,
        PartnerCompanyItemView,
        // Support
        SupportUserRef,
        SupportAttachmentView,
        SupportMessageView,
        SupportTicketView,
        // Fiscal
        NFeSettingsInput,
        NFSeSettingsInput,
        FiscalSettingsInput,
        PrefectureCredentialsInput,
        FiscalDocumentView,
        EmailFiscalDocInput,
        FiscalEventView,
        PlatformFiscalSettingsView,
        PlatformFiscalDocumentView,
    )),
    tags(
        (name = "health", description = "Probes de saúde"),
        (name = "auth", description = "Autenticação, sessões, perfil e MFA"),
        (name = "company", description = "Dados e configurações da empresa atual"),
        (name = "users", description = "Usuários, convites, perfis e permissões"),
        (name = "registers", description = "Cadastros base (lojas, depósitos, produtos, parceiros, pagamentos)"),
        (name = "stock", description = "Estoque, kardex, ajustes, transferências e inventários"),
        (name = "utils", description = "Enums e consultas auxiliares"),
        (name = "contact", description = "Formulário público de contato"),
        (name = "platform", description = "Administração da plataforma")
    )
)]
pub struct ApiDoc;

/// Builds the full Axum router with OpenAPI + Scalar docs, security headers, X-Request-Id,
/// compression, body limit, and optional CORS.
///
/// Domain validation and in-API rate limiting are intentionally omitted (handled by Cloudflare).
pub fn build_router(state: Arc<AppState>) -> Router {
    let openapi = ApiDoc::openapi();
    let openapi_bytes = Bytes::from(
        serde_json::to_vec(&openapi).expect("serialize OpenAPI specification"),
    );

    let mut router = Router::new()
        .merge(routes::health::routes())
        .merge(routes::auth::routes())
        .merge(routes::users::routes())
        .merge(routes::registers::routes())
        .merge(routes::stock::routes())
        .merge(routes::finance::routes())
        .merge(routes::purchases::routes())
        .merge(routes::sales::routes())
        .merge(routes::contracts::routes())
        .merge(routes::serviceorders::router())
        .merge(routes::syncer::router())
        .merge(routes::dashboard::router())
        .merge(routes::reports::router())
        .merge(routes::billing::router())
        .merge(routes::platform::router())
        .merge(routes::support::router())
        .merge(routes::fiscal::router())
        .merge(routes::utils::routes())
        .merge(routes::contact::routes())
        .route(
            "/openapi/v1.json",
            get({
                let spec = openapi_bytes.clone();
                move || {
                    let spec = spec.clone();
                    async move {
                        (
                            [(
                                header::CONTENT_TYPE,
                                HeaderValue::from_static("application/json"),
                            )],
                            spec,
                        )
                    }
                }
            }),
        )
        .merge(Scalar::with_url("/docs", openapi))
        .with_state(state.clone());

    if let Some(cors) = build_cors(&state.settings) {
        router = router.layer(cors);
    }

    let compression_predicate = DefaultPredicate::new()
        .and(SizeAbove::new(1024))
        .and(NotForContentType::new("application/pdf"));

    let trace_layer = TraceLayer::new_for_http()
        .make_span_with(DefaultMakeSpan::new().level(Level::DEBUG))
        .on_request(DefaultOnRequest::new().level(Level::DEBUG))
        .on_response(DefaultOnResponse::new().level(Level::DEBUG));

    router
        .layer(DefaultBodyLimit::max(state.settings.max_body_bytes))
        .layer(middleware::from_fn_with_state(
            state.clone(),
            security_headers_middleware,
        ))
        .layer(middleware::from_fn(request_id_middleware))
        .layer(
            CompressionLayer::new()
                .gzip(true)
                .quality(CompressionLevel::Fastest)
                .compress_when(compression_predicate),
        )
        .layer(trace_layer)
}

fn build_cors(s: &Settings) -> Option<CorsLayer> {
    if !s.cors_enabled {
        return None;
    }
    let mut origins = Vec::new();
    for raw in [&s.admin_url, &s.web_url, &s.website_url] {
        for part in raw.split(',') {
            let trimmed = part.trim().trim_end_matches('/');
            if !trimmed.is_empty()
                && let Ok(val) = HeaderValue::from_str(trimmed)
            {
                origins.push(val);
            }
        }
    }
    if origins.is_empty() {
        return None;
    }
    let exposed = [
        header::LINK,
        HeaderName::from_static("x-total-count"),
        HeaderName::from_static("x-request-id"),
        header::CONTENT_DISPOSITION,
        header::RETRY_AFTER,
    ];
    Some(
        CorsLayer::new()
            .allow_origin(AllowOrigin::list(origins))
            .allow_methods([
                Method::GET,
                Method::POST,
                Method::PUT,
                Method::PATCH,
                Method::DELETE,
                Method::OPTIONS,
            ])
            .allow_headers([
                header::AUTHORIZATION,
                header::CONTENT_TYPE,
                header::ACCEPT,
                HeaderName::from_static("x-request-id"),
            ])
            .allow_credentials(true)
            .expose_headers(exposed),
    )
}

async fn security_headers_middleware(
    State(state): State<Arc<AppState>>,
    req: Request,
    next: Next,
) -> Response {
    let path = req.uri().path();
    let is_auth = path.starts_with("/v1/auth/") || path.starts_with("/v1/platform/auth/");
    let tls_enabled = !state.settings.tls_cert_file.is_empty();
    let mut res = next.run(req).await;
    let headers = res.headers_mut();
    headers.insert(
        header::X_CONTENT_TYPE_OPTIONS,
        HeaderValue::from_static("nosniff"),
    );
    headers.insert(header::X_FRAME_OPTIONS, HeaderValue::from_static("DENY"));
    headers.insert(
        header::REFERRER_POLICY,
        HeaderValue::from_static("no-referrer"),
    );
    headers.insert(
        HeaderName::from_static("permissions-policy"),
        HeaderValue::from_static("camera=(), microphone=(), geolocation=()"),
    );
    if tls_enabled {
        headers.insert(
            header::STRICT_TRANSPORT_SECURITY,
            HeaderValue::from_static("max-age=63072000; includeSubDomains"),
        );
    }
    if is_auth {
        headers.insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
    }
    res
}

#[cfg(test)]
mod tests {
    use super::*;
    use axum::body::Body;
    use axum::http::StatusCode;
    use http_body_util::BodyExt;
    use tower::ServiceExt;

    use crate::core::{
        crypto::{new_recovery_codes, password_policy_errors, take_recovery_code},
        ids::{is_valid_gtin, new_id, now_utc, slugify},
        storage::Storage,
    };

    fn test_state() -> Arc<AppState> {
        let mut settings = Settings::from_lookup(|_| None).unwrap();
        settings.storage_backend = "memory".into();
        settings.mail_mock = true;
        settings.external_lookups_enabled = false;
        settings.platform_totp_key = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=".into();

        let db = sqlx::postgres::PgPoolOptions::new()
            .connect_lazy(&settings.database_url)
            .unwrap();

        let jwt = JwtService::from_pem_pair(
            settings.jwt_issuer.clone(),
            settings.jwt_audience.clone(),
            TEST_RSA_PRIV_PEM,
            TEST_RSA_PUB_PEM,
        )
        .unwrap();

        let storage = Arc::new(Storage::Memory(Default::default()));
        Arc::new(AppState {
            lookups: Lookups::from_settings(&settings),
            images: Images::new(storage, &settings),
            mailer: Mailer::from_settings(&settings),
            sealer: Sealer::from_settings(&settings).unwrap(),
            passwords: Passwords::new(1),
            access_cache: Arc::new(AccessCache::new()),
            health_cache: HealthCache::default(),
            change_hub: Arc::new(ChangeHub::new()),
            report_permits: Arc::new(Semaphore::new(settings.report_max_concurrent.max(1))),
            draining: AtomicBool::new(false),
            jwt,
            db,
            settings,
        })
    }

    const TEST_RSA_PRIV_PEM: &[u8] = include_bytes!("../tests/fixtures/test_jwt_private.pem");
    const TEST_RSA_PUB_PEM: &[u8] = include_bytes!("../tests/fixtures/test_jwt_public.pem");

    #[tokio::test]
    async fn health_live_and_openapi_and_validation_work() {
        let app = build_router(test_state());

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .uri("/health/live")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::OK);
        assert!(res.headers().contains_key("x-request-id"));
        assert_eq!(
            res.headers().get("x-content-type-options").unwrap(),
            "nosniff"
        );
        let body = res.into_body().collect().await.unwrap().to_bytes();
        let v: serde_json::Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(v["status"], "UP");

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .uri("/openapi/v1.json")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::OK);
        let spec_bytes = res.into_body().collect().await.unwrap().to_bytes();
        let spec: serde_json::Value = serde_json::from_slice(&spec_bytes).unwrap();
        assert!(spec["paths"]["/v1/auth/signin"].is_object());
        assert!(spec["paths"]["/v1/users"].is_object());
        assert!(spec["paths"]["/v1/roles"].is_object());
        assert!(spec["paths"]["/v1/products"].is_object());
        assert!(spec["paths"]["/v1/partners"].is_object());
        assert!(spec["paths"]["/v1/stock/balances"].is_object());
        assert!(spec["paths"]["/v1/inventory-counts"].is_object());
        assert!(spec["paths"]["/v1/cost-centers"].is_object());
        assert!(spec["paths"]["/v1/financial-accounts/{id}/statement"].is_object());
        assert!(spec["paths"]["/v1/financial-categories/tree"].is_object());
        assert!(spec["paths"]["/v1/financial-titles"].is_object());
        assert!(spec["paths"]["/v1/financial-installments/settle-batch"].is_object());
        assert!(spec["paths"]["/v1/financial-transactions/{id}/reverse"].is_object());
        assert!(spec["paths"]["/v1/financial-transfers"].is_object());
        assert!(spec["paths"]["/v1/purchase-orders/{id}/receive"].is_object());
        assert!(spec["paths"]["/v1/purchase-receipts/{id}/confirm"].is_object());
        assert!(spec["paths"]["/v1/sales-orders/calculate"].is_object());
        assert!(spec["paths"]["/v1/sales-orders/{id}/complete"].is_object());
        assert!(spec["paths"]["/v1/cash-sessions/open"].is_object());
        assert!(spec["paths"]["/v1/contract-templates/defaults"].is_object());
        assert!(spec["paths"]["/v1/service-orders"].is_object());
        assert!(spec["paths"]["/v1/service-orders/board"].is_object());
        assert!(spec["paths"]["/v1/service-orders/{id}/deliver"].is_object());
        assert!(spec["paths"]["/v1/service-orders/{id}/attachments"].is_object());
        assert!(spec["paths"]["/v1/service-orders/{id}/print"].is_object());
        assert!(spec["paths"]["/v1/service-order-questions"].is_object());
        assert!(spec["paths"]["/v1/sync/changes"].is_object());
        assert!(spec["paths"]["/v1/sync/events"].is_object());
        assert!(spec["paths"]["/v1/sync/devices"].is_object());
        assert!(spec["paths"]["/v1/dashboard/summary"].is_object());
        assert!(spec["paths"]["/v1/dashboard/sales-chart"].is_object());
        assert!(spec["paths"]["/v1/reports"].is_object());
        assert!(spec["paths"]["/v1/reports/{id}"].is_object());
        assert!(spec["paths"]["/v1/billing/subscription"].is_object());
        assert!(spec["paths"]["/v1/billing/mercadopago/webhook"].is_object());
        assert!(spec["paths"]["/v1/platform/auth/signin"].is_object());
        assert!(spec["paths"]["/v1/platform/companies"].is_object());
        assert!(spec["paths"]["/v1/platform/plans"].is_object());
        assert!(spec["paths"]["/v1/platform/partners"].is_object());
        assert!(spec["paths"]["/v1/platform/dashboard"].is_object());
        assert!(spec["paths"]["/v1/support/tickets"].is_object());
        assert!(spec["paths"]["/v1/platform/support/tickets"].is_object());
        assert!(spec["paths"]["/v1/fiscal/settings"].is_object());
        assert!(spec["paths"]["/v1/fiscal-documents"].is_object());
        assert!(spec["paths"]["/v1/platform/fiscal/settings"].is_object());

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .uri("/v1/utils/cep/123")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::UNPROCESSABLE_ENTITY);
        assert_eq!(
            res.headers().get(header::CONTENT_TYPE).unwrap(),
            "application/problem+json"
        );

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .uri("/v1/enums")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::UNAUTHORIZED);

        let res = app
            .oneshot(
                Request::builder()
                    .method(Method::POST)
                    .uri("/v1/contact")
                    .header(header::CONTENT_TYPE, "application/json")
                    .body(Body::from(r#"{"website":"https://spam.example"}"#))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::CREATED);
    }

    #[tokio::test]
    async fn auth_validation_no_store_and_approval_jwt() {
        let state = test_state();
        let app = build_router(state.clone());

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .method(Method::POST)
                    .uri("/v1/auth/signin")
                    .header(header::CONTENT_TYPE, "application/json")
                    .body(Body::from(r#"{"email":"","password":""}"#))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::UNPROCESSABLE_ENTITY);
        assert_eq!(res.headers().get(header::CACHE_CONTROL).unwrap(), "no-store");

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .method(Method::POST)
                    .uri("/v1/auth/signup")
                    .header(header::CONTENT_TYPE, "application/json")
                    .body(Body::from(
                        r#"{"user":{"name":"Ana","email":"ana@example.com","password":"123","acceptTerms":false},"company":{"cnpj":"00000000000000","legalName":"Loja","tradeName":"Loja"}}"#,
                    ))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::UNPROCESSABLE_ENTITY);

        let res = app
            .oneshot(
                Request::builder()
                    .uri("/v1/users")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::UNAUTHORIZED);

        assert!(!password_policy_errors(Some("short1"), "u@example.com").is_empty());
        assert!(password_policy_errors(Some("SenhaForte1"), "u@example.com").is_empty());

        let (codes, hashes) = new_recovery_codes();
        assert_eq!(codes.len(), 10);
        let left = take_recovery_code(&hashes, &codes[0]).expect("valid code");
        assert_eq!(left.len(), 9);
        assert!(take_recovery_code(&left, &codes[0]).is_none());

        let manager = new_id();
        let seller = new_id();
        let (tok, _) = state
            .jwt
            .issue_approval(manager, seller, "11222333000181", now_utc())
            .unwrap();
        let claims = state.jwt.validate_approval(&tok).unwrap();
        assert_eq!(claims.manager, manager);
        assert_eq!(claims.seller, seller);
        assert_eq!(claims.tenant, "11222333000181");
        assert!(state.jwt.validate(&tok).is_err());
    }

    #[test]
    fn gtin_and_slugify_helpers() {
        assert!(is_valid_gtin("7891000100103")); // EAN-13
        assert!(is_valid_gtin("4006381333931"));
        assert!(!is_valid_gtin("7891000100104"));
        assert!(!is_valid_gtin("12345"));
        assert_eq!(slugify("Peças e Acessórios!"), "pecas-e-acessorios");
        assert_eq!(slugify("  Água & Café 100% "), "agua-cafe-100");
    }

    #[test]
    fn finance_split_and_purchases_apportion() {
        use chrono::NaiveDate;
        use rust_decimal::Decimal;
        use std::str::FromStr;

        let d0 = NaiveDate::from_ymd_opt(2026, 1, 31).unwrap();
        let dues = crate::routes::finance::service::split_monthly(
            Decimal::from_str("100.00").unwrap(),
            3,
            d0,
        )
        .unwrap();
        assert_eq!(dues.len(), 3);
        assert_eq!(dues[0].amount, Decimal::from_str("33.34").unwrap());
        assert_eq!(dues[1].amount, Decimal::from_str("33.33").unwrap());
        assert_eq!(dues[2].amount, Decimal::from_str("33.33").unwrap());
        assert_eq!(dues[1].due_date, NaiveDate::from_ymd_opt(2026, 2, 28).unwrap());
        assert_eq!(dues[2].due_date, NaiveDate::from_ymd_opt(2026, 3, 31).unwrap());

        let shares = crate::routes::purchases::apportion(
            Decimal::from_str("10.00").unwrap(),
            &[
                Decimal::from_str("100.00").unwrap(),
                Decimal::from_str("100.00").unwrap(),
                Decimal::from_str("100.00").unwrap(),
            ],
            &[Decimal::ONE, Decimal::ONE, Decimal::ONE],
        );
        assert_eq!(shares[0], Decimal::from_str("3.33").unwrap());
        assert_eq!(shares[1], Decimal::from_str("3.33").unwrap());
        assert_eq!(shares[2], Decimal::from_str("3.34").unwrap());
    }
}
