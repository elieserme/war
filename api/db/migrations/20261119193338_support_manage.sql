-- The admin role of the companies that exist sees and answers every support ticket of its
-- company (auth/catalog: support.manage); the owner passes every check already
UPDATE public.role SET permission_codes = array_append(permission_codes, 'support.manage')
WHERE tenant_id IS NOT NULL AND is_system AND code = 'admin' AND NOT ('support.manage' = ANY (permission_codes));
