CREATE TABLE support_ticket (
    id uuid NOT NULL,
    number bigint GENERATED ALWAYS AS IDENTITY,
    company_id character varying(14) NOT NULL,
    user_id uuid,
    subject character varying(200) NOT NULL,
    category character varying(20) NOT NULL,
    status character varying(20) NOT NULL,
    opened_by character varying(10) NOT NULL,
    account_id uuid,
    last_message_at timestamp with time zone NOT NULL,
    closed_at timestamp with time zone,
    closed_by uuid,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT pk_support_ticket PRIMARY KEY (id),
    CONSTRAINT ck_support_ticket_category CHECK (category in ('question', 'problem', 'billing', 'suggestion')),
    CONSTRAINT ck_support_ticket_opened_by CHECK (opened_by in ('user', 'operator')),
    CONSTRAINT ck_support_ticket_status CHECK (status in ('waiting_support', 'waiting_user', 'closed')),
    CONSTRAINT fk_support_ticket_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id) ON DELETE SET NULL,
    CONSTRAINT fk_support_ticket_closed_by FOREIGN KEY (closed_by) REFERENCES platform_account (id) ON DELETE SET NULL,
    CONSTRAINT fk_support_ticket_company_id FOREIGN KEY (company_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_support_ticket_user_id FOREIGN KEY (user_id) REFERENCES custom_user (id) ON DELETE SET NULL
);

CREATE TABLE support_message (
    id uuid NOT NULL,
    ticket_id uuid NOT NULL,
    author character varying(10) NOT NULL,
    user_id uuid,
    account_id uuid,
    author_name character varying(255) NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_support_message PRIMARY KEY (id),
    CONSTRAINT ck_support_message_author CHECK (author in ('user', 'operator')),
    CONSTRAINT fk_support_message_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id) ON DELETE SET NULL,
    CONSTRAINT fk_support_message_ticket_id FOREIGN KEY (ticket_id) REFERENCES support_ticket (id) ON DELETE CASCADE,
    CONSTRAINT fk_support_message_user_id FOREIGN KEY (user_id) REFERENCES custom_user (id) ON DELETE SET NULL
);

CREATE TABLE support_attachment (
    id uuid NOT NULL,
    message_id uuid NOT NULL,
    file_name character varying(255) NOT NULL,
    content_type character varying(100) NOT NULL,
    size_bytes integer NOT NULL,
    storage_key character varying(500) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_support_attachment PRIMARY KEY (id),
    CONSTRAINT fk_support_attachment_message_id FOREIGN KEY (message_id) REFERENCES support_message (id) ON DELETE CASCADE
);

CREATE INDEX ix_support_attachment_message_id ON support_attachment (message_id);

CREATE INDEX ix_support_message_account_id ON support_message (account_id);

CREATE INDEX ix_support_message_ticket_id ON support_message (ticket_id, created_at);

CREATE INDEX ix_support_message_user_id ON support_message (user_id);

CREATE INDEX ix_support_ticket_account_id ON support_ticket (account_id);

CREATE INDEX ix_support_ticket_closed_by ON support_ticket (closed_by);

CREATE INDEX ix_support_ticket_company_id ON support_ticket (company_id, last_message_at);

CREATE INDEX ix_support_ticket_status ON support_ticket (status, last_message_at);

CREATE INDEX ix_support_ticket_user_id ON support_ticket (user_id);

CREATE UNIQUE INDEX uq_support_ticket_number ON support_ticket (number);
