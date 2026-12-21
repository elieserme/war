-- Modify "plan" table
ALTER TABLE "plan" ADD CONSTRAINT "ck_plan_max_fiscal_documents" CHECK ((max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1)), ADD COLUMN "max_fiscal_documents" integer NULL;
