ALTER TABLE subscription ADD partner_id uuid;

ALTER TABLE subscription ADD partner_since timestamp with time zone;

CREATE TABLE platform_partner (
    id uuid NOT NULL,
    kind character varying(20) NOT NULL DEFAULT 'other',
    name character varying(255) NOT NULL,
    document character varying(14),
    email character varying(255),
    phone character varying(20),
    referral_code character varying(30) NOT NULL,
    commission_percent numeric(5,2) NOT NULL DEFAULT 0.0,
    commission_months integer,
    pix_key character varying(255),
    status character varying(20) NOT NULL DEFAULT 'active',
    notes character varying(2000),
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    CONSTRAINT pk_platform_partner PRIMARY KEY (id),
    CONSTRAINT ck_platform_partner_commission_months CHECK (commission_months is null or commission_months > 0),
    CONSTRAINT ck_platform_partner_commission_percent CHECK (commission_percent >= 0 and commission_percent <= 100),
    CONSTRAINT ck_platform_partner_kind CHECK (kind in ('consultant', 'accountant', 'other')),
    CONSTRAINT ck_platform_partner_status CHECK (status in ('active', 'inactive'))
);

CREATE TABLE partner_payout (
    id uuid NOT NULL,
    partner_id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    paid_at date NOT NULL,
    method character varying(30) NOT NULL,
    reference character varying(255),
    account_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_partner_payout PRIMARY KEY (id),
    CONSTRAINT ck_partner_payout_amount CHECK (amount > 0),
    CONSTRAINT fk_partner_payout_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id),
    CONSTRAINT fk_partner_payout_partner_id FOREIGN KEY (partner_id) REFERENCES platform_partner (id)
);

CREATE TABLE partner_commission (
    id uuid NOT NULL,
    partner_id uuid NOT NULL,
    company_id character varying(14) NOT NULL,
    company_name character varying(255) NOT NULL,
    invoice_id uuid NOT NULL,
    base numeric(12,2) NOT NULL,
    percent numeric(5,2) NOT NULL,
    amount numeric(12,2) NOT NULL,
    payout_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_partner_commission PRIMARY KEY (id),
    CONSTRAINT ck_partner_commission_amount CHECK (amount <> 0),
    CONSTRAINT fk_partner_commission_invoice_id FOREIGN KEY (invoice_id) REFERENCES invoice (id),
    CONSTRAINT fk_partner_commission_partner_id FOREIGN KEY (partner_id) REFERENCES platform_partner (id),
    CONSTRAINT fk_partner_commission_payout_id FOREIGN KEY (payout_id) REFERENCES partner_payout (id)
);

CREATE INDEX ix_subscription_partner_id ON subscription (partner_id);

CREATE INDEX ix_platform_account_partner_id ON platform_account (partner_id);

ALTER TABLE platform_account ADD CONSTRAINT ck_platform_account_partner CHECK (((role)::text = 'partner'::text) = (partner_id IS NOT NULL));

CREATE INDEX ix_partner_commission_invoice_id ON partner_commission (invoice_id);

CREATE INDEX ix_partner_commission_partner_id ON partner_commission (partner_id, payout_id);

CREATE INDEX ix_partner_commission_payout_id ON partner_commission (payout_id);

CREATE UNIQUE INDEX uq_partner_commission_invoice ON partner_commission (invoice_id) WHERE amount > 0;

CREATE INDEX ix_partner_payout_account_id ON partner_payout (account_id);

CREATE INDEX ix_partner_payout_partner_id ON partner_payout (partner_id);

CREATE UNIQUE INDEX uq_platform_partner_referral_code ON platform_partner (referral_code);

ALTER TABLE platform_account ADD CONSTRAINT fk_platform_account_partner_id FOREIGN KEY (partner_id) REFERENCES platform_partner (id);

ALTER TABLE subscription ADD CONSTRAINT fk_subscription_partner_id FOREIGN KEY (partner_id) REFERENCES platform_partner (id);
