package net.decisao.store;

import jakarta.persistence.*;
import net.decisao.custom.CustomBaseModel;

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
