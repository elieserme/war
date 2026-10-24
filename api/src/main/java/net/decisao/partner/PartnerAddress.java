package net.decisao.partner;

import java.util.Locale;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import net.decisao.custom.CustomDocuments;
import org.hibernate.envers.Audited;

// An address of a partner, kept with it (03 §4)
@Entity
@Audited
@Table(indexes = @Index(name = "idx_partner_address_partner", columnList = "partnerId"))
public class PartnerAddress extends CustomBaseModel {

    @NotNull
    @Pattern(regexp = "main|billing|shipping|other")
    public String kind = "main";

    @Pattern(regexp = "[0-9]{8}", message = "CEP deve ter 8 dígitos.")
    public String zipCode;

    @NotBlank
    @Size(max = 255)
    public String street;

    @Size(max = 20)
    public String number;

    @Size(max = 255)
    public String complement;

    @Size(max = 255)
    public String district;

    @NotBlank
    @Size(max = 255)
    public String city;

    @Pattern(regexp = "[0-9]{7}")
    public String cityIbgeCode;

    @NotNull
    @Pattern(regexp = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO",
            message = "UF inválida.")
    public String state;

    @NotNull
    @Pattern(regexp = "[A-Z]{2}")
    public String country = "BR";

    @NotNull
    public Boolean isDefault = false;

    public void setZipCode(String zipCode) {
        this.zipCode = CustomDocuments.digits(zipCode);
    }

    public void setState(String state) {
        this.state = state == null ? null : state.trim().toUpperCase(Locale.ROOT);
    }
}
