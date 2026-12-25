-- Install only. Enable each policy after all application instances set the local scope.
CREATE POLICY product_scope ON public.product FOR ALL
    USING (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    )
    WITH CHECK (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    );
