ALTER TABLE service_order ADD offline_at timestamp with time zone;

CREATE TABLE service_order_question (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    question character varying(500) NOT NULL,
    answer_type character varying(10) NOT NULL DEFAULT 'text',
    options text[] NOT NULL DEFAULT ('{}'),
    required boolean NOT NULL DEFAULT FALSE,
    position smallint NOT NULL DEFAULT 0,
    active boolean NOT NULL DEFAULT TRUE,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_service_order_question PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_service_order_question_answer_type CHECK (answer_type in ('text', 'yes_no', 'choice')),
    CONSTRAINT fk_service_order_question_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE service_order_answer (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    service_order_id uuid NOT NULL,
    line smallint NOT NULL,
    question_id uuid NOT NULL,
    question character varying(500) NOT NULL,
    answer_type character varying(10) NOT NULL,
    answer character varying(2000) NOT NULL,
    created_at timestamp with time zone,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    CONSTRAINT pk_service_order_answer PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_service_order_answer_answer_type CHECK (answer_type in ('text', 'yes_no', 'choice')),
    CONSTRAINT fk_service_order_answer_question_id FOREIGN KEY (tenant_id, question_id) REFERENCES service_order_question (tenant_id, id),
    CONSTRAINT fk_service_order_answer_service_order_id FOREIGN KEY (tenant_id, service_order_id) REFERENCES service_order (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_service_order_answer_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE INDEX ix_service_order_answer_question_id ON service_order_answer (tenant_id, question_id);

CREATE INDEX ix_service_order_answer_service_order_id ON service_order_answer (tenant_id, service_order_id);

CREATE INDEX ix_service_order_question_position ON service_order_question (tenant_id, position);

UPDATE role SET permission_codes = array_append(permission_codes, 'support.manage')
WHERE tenant_id IS NOT NULL AND is_system AND code = 'admin' AND NOT ('support.manage' = ANY (permission_codes));
UPDATE role SET permission_codes = array_cat(permission_codes, ARRAY['fiscal.read', 'fiscal.manage']::text[])
WHERE tenant_id IS NOT NULL AND is_system AND code = 'admin' AND NOT ('fiscal.manage' = ANY (permission_codes));
UPDATE role SET permission_codes = array_append(permission_codes, 'fiscal.read')
WHERE tenant_id IS NOT NULL AND is_system AND code = 'manager' AND NOT ('fiscal.read' = ANY (permission_codes));
UPDATE role SET permission_codes = array_append(permission_codes, 'fiscal.issue')
WHERE tenant_id IS NOT NULL AND is_system AND code IN ('admin', 'manager') AND NOT ('fiscal.issue' = ANY (permission_codes));
UPDATE role SET permission_codes = array_append(permission_codes, 'sales.offline')
WHERE 'sales.create' = ANY (permission_codes) AND NOT 'sales.offline' = ANY (permission_codes);
UPDATE role SET permission_codes = array_append(permission_codes, 'service_orders.offline')
WHERE 'service_orders.create' = ANY (permission_codes) AND NOT 'service_orders.offline' = ANY (permission_codes);
UPDATE role SET permission_codes = array_append(permission_codes, 'service_order_questions.read')
WHERE ('service_orders.create' = ANY (permission_codes) OR 'service_orders.update' = ANY (permission_codes))
  AND NOT 'service_order_questions.read' = ANY (permission_codes);
UPDATE role SET permission_codes = permission_codes || ARRAY['service_order_questions.create', 'service_order_questions.update',
  'service_order_questions.delete', 'service_order_questions.trash', 'service_order_questions.audit']::text[]
WHERE tenant_id IS NOT NULL AND is_system AND code IN ('admin', 'manager')
  AND NOT 'service_order_questions.create' = ANY (permission_codes);
UPDATE role SET permission_codes = permission_codes || ARRAY['contract_templates.read', 'contract_templates.create',
  'contract_templates.update', 'contract_templates.delete', 'contract_templates.trash', 'contract_templates.audit']::text[]
WHERE tenant_id IS NOT NULL AND is_system AND code IN ('admin', 'manager')
  AND NOT 'contract_templates.read' = ANY (permission_codes);
