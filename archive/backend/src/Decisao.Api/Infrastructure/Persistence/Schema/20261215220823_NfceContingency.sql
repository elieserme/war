ALTER TABLE fiscal_document ADD contingency jsonb;

CREATE TABLE nfce_station (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    name character varying(100) NOT NULL,
    series smallint NOT NULL,
    seen_at timestamp with time zone NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    CONSTRAINT pk_nfce_station PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_nfce_station_series CHECK ((series >= 1) AND (series <= 889)),
    CONSTRAINT fk_nfce_station_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX uq_nfce_station_series ON nfce_station (tenant_id, series);
