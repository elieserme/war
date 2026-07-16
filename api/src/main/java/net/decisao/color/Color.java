package net.decisao.color;

import jakarta.persistence.*;
import net.decisao.auth.Company;
import net.decisao.custom.CustomUuid7Id;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import java.util.UUID;

import org.hibernate.annotations.CreationTimestamp;
import org.hibernate.annotations.SoftDelete;
import org.hibernate.annotations.SoftDeleteType;
import org.hibernate.annotations.TenantId;
import org.hibernate.annotations.UpdateTimestamp;

import com.fasterxml.jackson.annotation.JsonIgnore;
import net.decisao.custom.CustomBaseModel;

@Entity
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "companyId" }, name = "color_uni_name_company") })
public class Color extends CustomBaseModel {

    public String name;

    public String rgb;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
