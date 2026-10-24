package net.decisao.auth;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.Table;
import net.decisao.custom.CustomTenantSchemas;

// Catalog of permissions (04 §2.1), seeded by the migrations and read only
@Entity
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "permission")
public class Permission extends PanacheEntityBase {

    @Id
    public String code;

    public String module;

    public String description;
}
