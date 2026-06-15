package net.decisao.model;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;

import org.eclipse.microprofile.openapi.annotations.media.Schema;
import org.hibernate.envers.Audited;

import com.fasterxml.jackson.annotation.JsonIgnore;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name" }, name = "company_uni_name") })
public class Company extends PanacheEntityBase {

    @Id
    @Column(length = 14, updatable = false, nullable = false)
    @Schema(description = "The unique identifier for the company, aka CNPJ or CPF")
    public String id;

    @JsonIgnore
    @Version
    public int version;    

    public String name;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
