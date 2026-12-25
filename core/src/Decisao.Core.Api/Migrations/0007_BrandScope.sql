-- Install only. Enable each policy after all application instances set the local scope.
CREATE POLICY brand_scope ON public.brand FOR ALL
    USING (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    )
    WITH CHECK (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    );

CREATE POLICY brand_model_scope ON public.brand_model FOR ALL
    USING (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    )
    WITH CHECK (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    );
