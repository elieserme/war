using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Core.Migrations.Migrations;

public partial class _20261222183540_CompanyScope
{
    private static void InstallCompanyFunctions(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION public.core_bind_company() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE owner_id uuid;
            BEGIN
                CASE TG_TABLE_NAME
                    WHEN 'support_message' THEN
                        SELECT company_uuid INTO owner_id FROM public.support_ticket WHERE id = NEW.ticket_id;
                    WHEN 'support_attachment' THEN
                        SELECT company_uuid INTO owner_id FROM public.support_message WHERE id = NEW.message_id;
                    WHEN 'invoice_refund' THEN
                        SELECT company_uuid INTO owner_id FROM public.invoice WHERE id = NEW.invoice_id;
                    ELSE
                        SELECT company_uuid INTO owner_id FROM public.company WHERE id = NEW.company_id;
                END CASE;
                IF owner_id IS NULL OR (NEW.company_uuid IS NOT NULL AND NEW.company_uuid <> owner_id) THEN
                    RAISE EXCEPTION 'Invalid company scope' USING ERRCODE = '23503';
                END IF;
                NEW.company_uuid := owner_id;
                RETURN NEW;
            END $$;

            CREATE OR REPLACE FUNCTION public.core_audit_write() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE
                hidden constant text[] := ARRAY[
                    'password_hint','token_hash','push_token','nfse_city_credentials','nfse_prefecture_sealed',
                    'nfce_csc_sealed','certificate_subject','certificate_serial','certificate_thumbprint',
                    'request','messages','xml_path','pdf_path','link_url','consult_url','qr_code','access_key',
                    'verification_code','invoice_key','pix_key','pix_copy_paste','account_number','bar_code',
                    'authorization_code','storage_key','path','thumb_path','settings','body','ip','user_agent',
                    'customer_signature_path','technician_signature_path'
                ];
                previous jsonb;
                current_row jsonb;
                identity_row jsonb;
                actor uuid := nullif(current_setting('core.actor_id', true), '')::uuid;
                entity_key text;
                operation text;
            BEGIN
                IF TG_OP <> 'INSERT' THEN previous := to_jsonb(OLD) - hidden; END IF;
                IF TG_OP <> 'DELETE' THEN current_row := to_jsonb(NEW) - hidden; END IF;
                identity_row := coalesce(current_row, previous);
                entity_key := CASE TG_TABLE_NAME
                    WHEN 'membership_role' THEN concat(identity_row->>'membership_id', '/', identity_row->>'role_id')
                    WHEN 'membership_store' THEN concat(identity_row->>'membership_id', '/', identity_row->>'store_id')
                    WHEN 'user_company' THEN identity_row->>'membership_id'
                    WHEN 'document_sequence' THEN identity_row->>'key'
                    WHEN 'fiscal_settings' THEN identity_row->>'company_uuid'
                    WHEN 'subscription' THEN identity_row->>'company_id'
                    ELSE identity_row->>'id'
                END;
                operation := CASE
                    WHEN TG_OP = 'INSERT' THEN 'create'
                    WHEN TG_OP = 'DELETE' THEN 'delete'
                    WHEN previous->>'deleted_at' IS NULL AND current_row->>'deleted_at' IS NOT NULL THEN 'delete'
                    WHEN previous->>'deleted_at' IS NOT NULL AND current_row->>'deleted_at' IS NULL THEN 'restore'
                    ELSE 'update'
                END;
                INSERT INTO public.audit_logs
                    (company_uuid, user_id, entity_name, entity_id, action, old_values, new_values, created_at)
                VALUES ((identity_row->>'company_uuid')::uuid, actor, TG_ARGV[0], entity_key, operation,
                        previous, current_row, clock_timestamp());
                RETURN NULL;
            END $$;

            CREATE OR REPLACE FUNCTION public.core_live_parent() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE alive boolean;
            BEGIN
                EXECUTE format('SELECT true FROM public.%I
                    WHERE company_uuid = $1 AND id = $2 AND deleted_at IS NULL FOR KEY SHARE', TG_ARGV[0])
                    INTO alive USING NEW.company_uuid, (to_jsonb(NEW)->>TG_ARGV[1])::uuid;
                IF alive IS NOT TRUE THEN
                    RAISE EXCEPTION 'Inactive reference on %.%', TG_TABLE_NAME, TG_ARGV[1] USING ERRCODE = '23503';
                END IF;
                RETURN NEW;
            END $$;

            CREATE OR REPLACE FUNCTION public.core_live_children() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE used boolean;
            BEGIN
                IF NEW.deleted_at IS NOT NULL THEN
                    EXECUTE format('SELECT id FROM public.%I WHERE company_uuid = $1 AND id = $2 FOR UPDATE',
                        TG_TABLE_NAME) USING NEW.company_uuid, NEW.id;
                END IF;
                IF TG_ARGV[2] = 'cascade' THEN
                    EXECUTE format('UPDATE public.%I SET deleted_at = $1 %s
                        WHERE company_uuid = $2 AND %I = $3 AND deleted_at IS NOT DISTINCT FROM $4',
                        TG_ARGV[0], CASE WHEN TG_ARGV[0] = 'warehouse'
                            THEN ', updated_at = now(), updated_by = $5' ELSE '' END, TG_ARGV[1])
                        USING NEW.deleted_at, NEW.company_uuid, NEW.id, OLD.deleted_at, NEW.updated_by;
                ELSIF NEW.deleted_at IS NOT NULL THEN
                    EXECUTE format('SELECT true FROM public.%I
                        WHERE company_uuid = $1 AND %I = $2 AND deleted_at IS NULL LIMIT 1 FOR SHARE',
                        TG_ARGV[0], TG_ARGV[1]) INTO used USING NEW.company_uuid, NEW.id;
                    IF used THEN
                        RAISE EXCEPTION 'Active reference on %.%', TG_ARGV[0], TG_ARGV[1] USING ERRCODE = '23503';
                    END IF;
                END IF;
                RETURN NULL;
            END $$;
            """);
}
