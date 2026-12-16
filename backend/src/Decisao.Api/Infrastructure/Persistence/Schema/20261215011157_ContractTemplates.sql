CREATE TABLE contract_template (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    kind character varying(20) NOT NULL,
    name character varying(255) NOT NULL,
    body character varying(50000) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_contract_template PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_contract_template_kind CHECK (kind in ('sale', 'service_order')),
    CONSTRAINT fk_contract_template_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX uq_contract_template_kind ON contract_template (tenant_id, kind);
