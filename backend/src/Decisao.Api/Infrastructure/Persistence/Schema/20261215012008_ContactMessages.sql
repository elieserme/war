CREATE TABLE contact_message (
    id uuid NOT NULL,
    number bigint GENERATED ALWAYS AS IDENTITY,
    name character varying(255) NOT NULL,
    email character varying(255) NOT NULL,
    phone character varying(40),
    subject character varying(200) NOT NULL,
    message text NOT NULL,
    locale character varying(10) NOT NULL DEFAULT 'pt-br',
    status character varying(20) NOT NULL DEFAULT 'open',
    ip character varying(45),
    last_activity_at timestamp with time zone NOT NULL,
    replied_at timestamp with time zone,
    closed_at timestamp with time zone,
    closed_by uuid,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT pk_contact_message PRIMARY KEY (id),
    CONSTRAINT ck_contact_message_locale CHECK (locale in ('pt-br', 'en', 'es')),
    CONSTRAINT ck_contact_message_status CHECK (status in ('open', 'replied', 'closed')),
    CONSTRAINT fk_contact_message_closed_by FOREIGN KEY (closed_by) REFERENCES platform_account (id) ON DELETE SET NULL
);

CREATE TABLE contact_reply (
    id uuid NOT NULL,
    contact_id uuid NOT NULL,
    account_id uuid,
    author_name character varying(255) NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_contact_reply PRIMARY KEY (id),
    CONSTRAINT fk_contact_reply_account_id FOREIGN KEY (account_id) REFERENCES platform_account (id) ON DELETE SET NULL,
    CONSTRAINT fk_contact_reply_contact_id FOREIGN KEY (contact_id) REFERENCES contact_message (id) ON DELETE CASCADE
);

CREATE INDEX ix_contact_message_closed_by ON contact_message (closed_by);

CREATE INDEX ix_contact_message_created_at ON contact_message (created_at);

CREATE INDEX ix_contact_message_status ON contact_message (status, last_activity_at);

CREATE UNIQUE INDEX uq_contact_message_number ON contact_message (number);

CREATE INDEX ix_contact_reply_account_id ON contact_reply (account_id);

CREATE INDEX ix_contact_reply_contact_id ON contact_reply (contact_id, created_at);
