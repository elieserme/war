-- The plans of the website (10 §3.3): Essencial free, up to 2 users and one store, the plan of the
-- signup; Empresarial R$ 499/month, up to 10 users, several stores; Enterprise on request, not
-- public (the operator assigns it, with the price of the contract), unlimited users and stores.
-- Profissional is no longer sold: the companies on it keep it, and its price, until the operator
-- moves them; it leaves the list of plans.
UPDATE "plan" SET "name" = 'Essencial', "description" = 'Para começar: uma loja e até 2 usuários', "price" = 0,
  "max_users" = 2, "max_stores" = 1, "active" = true, "public" = true, "sort_order" = 1, "updated_at" = now()
WHERE "code" = 'essencial';
UPDATE "plan" SET "name" = 'Empresarial', "description" = 'Até 10 usuários, com várias lojas e depósitos', "price" = 499.00,
  "max_users" = 10, "max_stores" = NULL, "active" = true, "public" = true, "sort_order" = 2, "updated_at" = now()
WHERE "code" = 'empresarial';
UPDATE "plan" SET "active" = false, "public" = false, "is_default" = false, "sort_order" = 9, "updated_at" = now()
WHERE "code" = 'profissional';
INSERT INTO "plan" ("id", "code", "name", "description", "price", "max_users", "max_stores", "active", "public", "is_default", "sort_order", "created_at") VALUES
  ('01a1f000-0000-7000-8000-000000000004', 'enterprise', 'Enterprise', 'Usuários e lojas ilimitados, implantação assistida e atendimento prioritário (sob consulta)',
   499.00, NULL, NULL, true, false, false, 3, now())
ON CONFLICT ("code") DO NOTHING;
