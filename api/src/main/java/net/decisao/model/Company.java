package net.decisao.model;

import net.decisao.custom.CustomUuid7Str;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;

import org.hibernate.envers.Audited;

import com.fasterxml.jackson.annotation.JsonIgnore;

import java.util.Optional;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name" }, name = "company_uni_name"),
        @UniqueConstraint(columnNames = { "cpfCnpj" }, name = "company_uni_cpfcnpj") })
public class Company extends PanacheEntityBase {

    @Id
    @CustomUuid7Str
    @Column(length = 36)
    public String id;

    @JsonIgnore
    @Version
    public int version;    

    public String name;

    public String cpfCnpj;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

    public static Optional<Company> findByCpfCnpjOptional(String cpfCnpj) {
        return find("cpfCnpj", cpfCnpj).singleResultOptional();
    }

}
