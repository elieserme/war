DROP INDEX uq_fiscal_document_number;

ALTER TABLE fiscal_document DROP CONSTRAINT ck_fiscal_document_kind;

ALTER TABLE fiscal_settings ADD nfce_csc_id integer;

ALTER TABLE fiscal_settings ADD nfce_csc_sealed text;

ALTER TABLE fiscal_settings ADD nfce_enabled boolean NOT NULL DEFAULT FALSE;

ALTER TABLE fiscal_settings ADD nfce_environment character varying(20) NOT NULL DEFAULT 'homologacao';

ALTER TABLE fiscal_settings ADD nfce_next_number_homologacao integer NOT NULL DEFAULT 1;

ALTER TABLE fiscal_settings ADD nfce_next_number_producao integer NOT NULL DEFAULT 1;

ALTER TABLE fiscal_settings ADD nfce_series smallint NOT NULL DEFAULT 1;

ALTER TABLE fiscal_event ADD model smallint NOT NULL DEFAULT 55;

ALTER TABLE fiscal_document ADD consult_url character varying(255);

ALTER TABLE fiscal_document ADD qr_code character varying(1000);

ALTER TABLE fiscal_settings ADD CONSTRAINT ck_fiscal_settings_nfce_environment CHECK ((nfce_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]));

ALTER TABLE fiscal_event ADD CONSTRAINT ck_fiscal_event_model CHECK (model = ANY (ARRAY[55, 65]));

CREATE UNIQUE INDEX uq_fiscal_document_number ON fiscal_document (tenant_id, kind, environment, series, number) WHERE ((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text])) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]));

ALTER TABLE fiscal_document ADD CONSTRAINT ck_fiscal_document_kind CHECK ((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text, 'nfse'::text]));
