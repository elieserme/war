package net.decisao.store;

import java.util.Locale;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.Size;
import net.decisao.auth.Cnpj;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name" }, name = "store_uni_name") })
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
public class Store extends CustomBaseModel {

    @NotBlank
    @Size(max = 255)
    public String name;

    // Optional; checked by StoreResourceV1 and kept without punctuation
    public String cnpj;

    // Names are kept and answered in upper case (02 §7.1)
    public String getName() {
        return name == null ? null : name.toUpperCase(Locale.ROOT);
    }

    public void setName(String name) {
        this.name = name == null ? null : name.toUpperCase(Locale.ROOT);
    }

    public String getCnpj() {
        return cnpj;
    }

    public void setCnpj(String cnpj) {
        this.cnpj = cnpj == null || cnpj.isBlank() ? null : Cnpj.normalize(cnpj);
    }

}
