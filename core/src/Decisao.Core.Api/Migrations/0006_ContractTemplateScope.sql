-- Install only. Enable each policy after all application instances set the local scope.
CREATE POLICY contract_template_scope ON public.contract_template FOR ALL
    USING (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    )
    WITH CHECK (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    );
