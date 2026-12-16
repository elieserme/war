ALTER TABLE custom_user ADD social_login_disabled_at timestamp with time zone;

ALTER TABLE custom_user ADD social_login_disabled_by character varying(20);

CREATE TABLE user_identity (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    provider character varying(20) NOT NULL,
    subject character varying(255) NOT NULL,
    email character varying(255),
    created_at timestamp with time zone NOT NULL,
    last_used_at timestamp with time zone,
    CONSTRAINT pk_user_identity PRIMARY KEY (id),
    CONSTRAINT ck_user_identity_provider CHECK (provider in ('google', 'apple')),
    CONSTRAINT fk_user_identity_user_id FOREIGN KEY (user_id) REFERENCES custom_user (id) ON DELETE CASCADE
);

ALTER TABLE custom_user ADD CONSTRAINT ck_custom_user_social_login_disabled_by CHECK (social_login_disabled_by in ('owner', 'platform'));

CREATE UNIQUE INDEX uq_user_identity_provider_subject ON user_identity (provider, subject);

CREATE UNIQUE INDEX uq_user_identity_user_id_provider ON user_identity (user_id, provider);
