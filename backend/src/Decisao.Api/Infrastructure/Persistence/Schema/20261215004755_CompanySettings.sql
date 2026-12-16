ALTER TABLE company ADD cnae character varying(7);

ALTER TABLE company ADD municipal_registration character varying(50);

ALTER TABLE company ADD settings jsonb NOT NULL DEFAULT ('{}');

ALTER TABLE company ADD website character varying(255);
