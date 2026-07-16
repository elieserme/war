package net.decisao.store;

import jakarta.persistence.*;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import java.util.UUID;

import org.hibernate.annotations.TenantId;
import com.fasterxml.jackson.annotation.JsonIgnore;
import net.decisao.custom.CustomBaseModel;

import net.decisao.auth.Company;
import net.decisao.custom.CustomUuid7Id;

@Entity
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "companyId" }, name = "store_uni_name_company") })
public class Store extends CustomBaseModel {

    public String name;

    public String cnpj;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

    public String getCnpj() {
        return cnpj;
    }

    public void setCnpj(String cnpj) {
        this.cnpj = cnpj;
    }

}
