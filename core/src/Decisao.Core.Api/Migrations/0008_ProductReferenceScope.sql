-- Install only. Enable each policy after all application instances set the local scope.
CREATE POLICY unit_scope ON public.unit FOR ALL
    USING (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    )
    WITH CHECK (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    );

CREATE POLICY product_category_scope ON public.product_category FOR ALL
    USING (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    )
    WITH CHECK (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    );
