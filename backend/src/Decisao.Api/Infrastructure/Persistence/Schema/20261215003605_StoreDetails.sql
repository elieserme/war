ALTER TABLE store ADD city character varying(255);

ALTER TABLE store ADD city_ibge_code character varying(7);

ALTER TABLE store ADD complement character varying(255);

ALTER TABLE store ADD district character varying(255);

ALTER TABLE store ADD email character varying(255);

ALTER TABLE store ADD image_path character varying(500);

ALTER TABLE store ADD is_headquarters boolean NOT NULL DEFAULT FALSE;

ALTER TABLE store ADD number character varying(20);

ALTER TABLE store ADD opening_hours character varying(500);

ALTER TABLE store ADD phone character varying(20);

ALTER TABLE store ADD state character varying(2);

ALTER TABLE store ADD state_registration character varying(30);

ALTER TABLE store ADD street character varying(255);

ALTER TABLE store ADD zip_code character varying(8);

update store set is_headquarters = true where id in
  (select distinct on (tenant_id) id from store order by tenant_id, created_at nulls first, id);

CREATE UNIQUE INDEX uq_store_headquarters ON store (tenant_id) WHERE is_headquarters;
