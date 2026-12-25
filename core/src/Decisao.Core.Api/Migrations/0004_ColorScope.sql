-- Enable only after every reader sets the transaction-local scope.
CREATE POLICY color_scope ON public.color FOR ALL
    USING (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    )
    WITH CHECK (
        tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
        AND company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid
    );
