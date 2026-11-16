-- A user is never removed from a company, only blocked (status suspended): the permission
-- users.delete is gone from the catalog, and from the roles that had it (the admin role of
-- every company, and any role made with it), so a role still saves with known codes only.
update "role" set "permission_codes" = array_remove("permission_codes", 'users.delete')
where 'users.delete' = any("permission_codes");
