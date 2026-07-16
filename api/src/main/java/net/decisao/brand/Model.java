package net.decisao.brand;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import io.quarkus.logging.Log;
import jakarta.persistence.*;
import net.decisao.auth.Company;
import net.decisao.custom.CustomUuid7Id;
import net.decisao.custom.CustomBaseModel;

import java.util.UUID;

import org.hibernate.annotations.TenantId;
import com.fasterxml.jackson.annotation.JsonIgnore;

@Entity
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "brandId" }, name = "model_uni_name_brand") })
public class Model extends CustomBaseModel {

    public String name;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
