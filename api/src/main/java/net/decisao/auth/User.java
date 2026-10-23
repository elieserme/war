package net.decisao.auth;

import net.decisao.custom.CustomAuditable;
import io.quarkus.security.jpa.Password;
import io.quarkus.security.jpa.UserDefinition;
import io.quarkus.security.jpa.Username;
import jakarta.persistence.*;
import io.quarkus.security.jpa.Roles;

import java.util.Optional;
import java.util.UUID;
import org.hibernate.annotations.CreationTimestamp;
import org.hibernate.annotations.UpdateTimestamp;
import net.decisao.custom.CustomAuditListener;
import net.decisao.custom.CustomPublicSchemaGuard;
import net.decisao.custom.CustomTenantSchemas;

import io.quarkus.elytron.security.common.BcryptUtil;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import com.fasterxml.jackson.annotation.JsonIgnore;
import org.hibernate.annotations.UuidGenerator;
import org.hibernate.envers.AuditTable;
import org.hibernate.envers.Audited;


@Entity
@Audited
@UserDefinition
@EntityListeners({ CustomAuditListener.class, CustomPublicSchemaGuard.class })
@AuditTable(value = "custom_user_rev", schema = CustomTenantSchemas.PUBLIC_SCHEMA)
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "custom_user", uniqueConstraints = {
        @UniqueConstraint(columnNames = { "email" }, name = "user_uni_email") })
public class User extends PanacheEntityBase implements CustomAuditable {

    @Id
    @UuidGenerator(style = UuidGenerator.Style.VERSION_7)
    public UUID id;

    @JsonIgnore
    @CreationTimestamp
    public java.time.Instant createdAt;

    @JsonIgnore
    public UUID createdBy;

    @JsonIgnore
    @UpdateTimestamp
    public java.time.Instant updatedAt;

    @JsonIgnore
    public UUID updatedBy;

    @Username
    public String email;

    @Password
    public String password;

    @Roles
    public String roles;

    @ManyToOne(targetEntity = Company.class, fetch = FetchType.EAGER)
    @JoinColumn(name = "companyId")
    public Company company;

    public String getRoles() {
        return roles.toUpperCase();
    }

    public void setRoles(String roles) {
        this.roles = roles.toUpperCase();
    }

    public void setCreatedBy(UUID createdBy) {
        this.createdBy = createdBy;
    }

    public void setUpdatedBy(UUID updatedBy) {
        this.updatedBy = updatedBy;
    }

    public static void add(String email, String password, String roles, String companyName, String cpfCnpj) {
        // Signup always creates the company; users join an existing one by invitation
        Company company = new Company();
        company.id = cpfCnpj;
        company.name = companyName;
        company.persist();
        User user = new User();
        user.email = email;
        user.password = BcryptUtil.bcryptHash(password);
        user.roles = roles;
        user.company = company;
        user.persist();
        // A duplicate company or email fails here, so CustomConstraintViolationMapper answers 409
        user.flush();
    }

    public static Optional<User> findByEmailOptional(String email) {
        return find("email", email).singleResultOptional();
    }
}
