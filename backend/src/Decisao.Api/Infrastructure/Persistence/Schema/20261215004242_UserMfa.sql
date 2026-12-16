ALTER TABLE custom_user ADD totp_enabled_at timestamp with time zone;

ALTER TABLE custom_user ADD totp_last_step bigint NOT NULL DEFAULT 0;

ALTER TABLE custom_user ADD totp_recovery_codes text[] NOT NULL DEFAULT ('{}');

ALTER TABLE custom_user ADD totp_secret character varying(255);
