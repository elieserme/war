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
import org.hibernate.annotations.SoftDelete;
import org.hibernate.annotations.SoftDeleteType;
import org.hibernate.annotations.UpdateTimestamp;
import java.util.UUID;
import net.decisao.custom.CustomAuditListener;

import io.quarkus.elytron.security.common.BcryptUtil;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import com.fasterxml.jackson.annotation.JsonIgnore;
import org.hibernate.annotations.UuidGenerator;
import org.hibernate.envers.Audited;


@Entity
@Audited
@UserDefinition
@SoftDelete(columnName = "deletedAt", strategy = SoftDeleteType.TIMESTAMP)
@EntityListeners(CustomAuditListener.class)
@Table(name = "custom_user", uniqueConstraints = {
        @UniqueConstraint(columnNames = { "email" }, name = "user_uni_email") })
public class User extends PanacheEntityBase implements CustomAuditable {

    @Id
    @UuidGenerator(style = UuidGenerator.Style.VERSION_7)
    public UUID id;

    @JsonIgnore
    @Version
    public int version;
    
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

    @JsonIgnore
    public UUID deletedBy;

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

    public void setDeletedBy(UUID deletedBy) {
        this.deletedBy = deletedBy;
    }

    public static void add(String email, String password, String roles, String companyName, String cpfCnpj) {
        Company company;
        Optional<Company> optionalCompany = Company.findByIdOptional(cpfCnpj);
        if (optionalCompany.isPresent()) {
            company = optionalCompany.get();
        } else {
            company = new Company();
            company.id = cpfCnpj;
            company.name = companyName;
            company.persist();
        }
        User user = new User();
        user.email = email;
        user.password = BcryptUtil.bcryptHash(password);
        user.roles = roles;
        user.company = company;
        user.persist();
    }

    public static Optional<User> findByEmailOptional(String email) {
        return find("email", email).singleResultOptional();
    }
}
