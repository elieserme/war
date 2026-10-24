package net.decisao.partner;

import java.util.Locale;

import jakarta.persistence.*;
import jakarta.validation.constraints.Email;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// A contact person of a partner, kept with it (03 §4)
@Entity
@Audited
@Table(indexes = @Index(name = "idx_partner_contact_partner", columnList = "partnerId"))
public class PartnerContact extends CustomBaseModel {

    @NotBlank
    @Size(max = 255)
    public String name;

    @Size(max = 255)
    public String role;

    @Email
    @Size(max = 255)
    public String email;

    @Size(max = 20)
    public String phone;

    @Size(max = 5000)
    public String notes;

    public void setEmail(String email) {
        this.email = email == null || email.isBlank() ? null : email.trim().toLowerCase(Locale.ROOT);
    }
}
