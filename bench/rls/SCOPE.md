# Escopo das tabelas do Core

Classificação inicial para a D60 em 24/12/2026. As 85 tabelas com `tenant_id` e `company_uuid` ficam agrupadas pelo fluxo que precisa ser validado antes de considerar uma política. A classificação indica o risco de usar uma política genérica. A [D62](catalog/README.md) amplia o piloto para dois cadastros planos. A [D63](contracts/README.md) inclui os modelos de contrato usados na impressão. A [D64](brands/README.md) cobre marcas e seus modelos. A [D65](../../docs/architecture/DECISIONS.md) inclui unidades e categorias de produtos. A [D66](products/README.md) abrange produtos. A instalação mantém as políticas desativadas. A seleção de estabelecimento e as permissões continuam sob responsabilidade da aplicação.

## Cadastro de empresa

- **Piloto** — `color`, `cost_center`, `service_order_question`, `contract_template`, `brand`, `brand_model`, `unit`, `product_category`, `product`.
- **Cadastros** — `financial_category`, `payment_method`, `payment_term`, `partner`, `partner_address`, `partner_contact`, `product_image`. Validar filhos, referências, anexos, exportações, detalhes que combinam autorização e dados e leitura offline.

## Empresa com autorização por loja ou depósito

- **Estrutura e estoque** — `store`, `warehouse`, `stock_balance`, `stock_lot`, `stock_lot_balance`, `stock_movement`, `stock_movement_lot`, `stock_reservation`, `stock_transfer`, `stock_transfer_item`, `inventory_count`, `inventory_count_item`. Validar transferências, restauração em cascata, lojas visíveis e cursores.
- **Operações** — `cash_session`, `purchase_order`, `purchase_order_item`, `purchase_receipt`, `purchase_receipt_item`, `sales_order`, `sales_order_item`, `sales_order_payment`, `service_order`, `service_order_answer`, `service_order_equipment`, `service_order_item`, `service_order_payment`, `service_order_status_history`. Validar transações completas, pagamentos e reenvio offline.

## Empresa com processos de integração ou manutenção

- **Financeiro** — `financial_account`, `financial_title`, `financial_installment`, `financial_transaction`, `financial_transfer`, `financial_operation`. Validar estornos, bloqueios, relatórios e conciliação.
- **Fiscal** — `fiscal_document`, `fiscal_event`, `fiscal_issuer`, `fiscal_series`, `fiscal_settings`, `fiscal_tax_rule`, `nfce_contingency`, `nfce_dispatch`, `nfce_signature`, `nfce_station`, `store_certificate`. Verificar fila, processamento assíncrono e escopo por estabelecimento.
- **Serviços compartilhados** — `attachment`, `document_sequence`, `operation_receipt`, `sync_device`, `audit_logs`, `audit_revision`, `audit_record`. Mapear gravações indiretas por gatilhos, tarefas sem sessão HTTP, retenção e sincronização.

## Vínculo, grupo de empresas e plataforma

- **Autorização** — `company`, `membership`, `membership_role`, `membership_store`, `role`, `user_company`, `invitation`, `refresh_token`. Há consultas anteriores à vinculação do contexto. Evitar dependências circulares com as funções de resolução da empresa.
- **Assinatura e atendimento** — `annual_seat_cycle`, `company_credit`, `invoice`, `invoice_refund`, `partner_commission`, `refund_notice`, `seat_addon`, `subscription`, `support_attachment`, `support_message`, `support_ticket`. Verificar empresa de cobrança, acesso do grupo, plataforma, parceiros e rotinas globais antes de restringir por empresa.

## Outras tabelas

As 19 tabelas sem o par de chaves ficam fora da política proposta. A ausência de `tenant_id` não autoriza exposição global. Há identidade, dados de plataforma, chaves e filas com controles próprios.

`acbr_token`, `company_deletion`, `contact_message`, `contact_reply`, `custom_user`, `email_outbox`, `partner_payout`, `password_reset_token`, `payment_event`, `permission`, `plan`, `platform_account`, `platform_audit`, `platform_fiscal_document`, `platform_fiscal_settings`, `platform_partner`, `platform_session`, `tenant`, `user_identity`.
