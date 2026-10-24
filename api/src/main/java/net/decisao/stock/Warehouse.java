package net.decisao.stock;

import java.util.Locale;
import java.util.UUID;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// Where the stock is, in a store; one default per store (03 §6)
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "code" }, name = "warehouse_uni_code"),
        indexes = @Index(name = "idx_warehouse_store", columnList = "storeId"))
public class Warehouse extends CustomBaseModel {

    @NotNull
    public UUID storeId;

    // Kept in upper case
    @NotBlank
    @Size(max = 20)
    public String code;

    @NotBlank
    @Size(max = 255)
    public String name;

    // Setting a default unsets the previous one of the store
    @NotNull
    public Boolean isDefault = false;

    // Sales may take from it
    @NotNull
    public Boolean allowSale = true;

    @NotNull
    public Boolean active = true;

    public void setCode(String code) {
        this.code = code == null ? null : code.trim().toUpperCase(Locale.ROOT);
    }
}
