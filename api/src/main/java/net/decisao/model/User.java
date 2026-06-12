package net.decisao.model;

import net.decisao.custom.CustomUuid7Id;
import io.quarkus.security.jpa.Password;
import io.quarkus.security.jpa.UserDefinition;
import io.quarkus.security.jpa.Username;
import jakarta.persistence.*;
import io.quarkus.security.jpa.Roles;

import java.util.Optional;
import java.util.UUID;

import io.quarkus.elytron.security.common.BcryptUtil;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import org.hibernate.envers.Audited;

import com.fasterxml.jackson.annotation.JsonIgnore;


@Entity
@Audited
@UserDefinition
@Table(name = "custom_user", uniqueConstraints = {
        @UniqueConstraint(columnNames = { "email" }, name = "user_uni_email") })
public class User extends PanacheEntityBase {

    @Id
    @CustomUuid7Id
    public UUID id;

    @JsonIgnore
    @Version
    public int version;    

    @Username
    public String email;

    @Password
    public String password;

    @Roles
    public String roles;

    @ManyToOne(fetch = FetchType.LAZY)
    @JoinColumn(name = "companyId", foreignKey=@ForeignKey(name="user_fk_company"))
    public Company company;

    public String getRoles() {
        return roles.toUpperCase();
    }

    public void setRoles(String roles) {
        this.roles = roles.toUpperCase();
    }

    public static void add(String email, String password, String roles, String companyName, String cpfCnpj) {
        Company company;
        Optional<Company> optionalCompany = Company.findByCpfCnpjOptional(cpfCnpj);
        if (optionalCompany.isPresent()) {
            company = optionalCompany.get();
        } else {
            company = new Company();
            company.cpfCnpj = cpfCnpj;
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
