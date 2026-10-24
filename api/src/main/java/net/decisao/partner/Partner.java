package net.decisao.partner;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;
import org.hibernate.type.SqlTypes;

import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.Email;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Past;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import net.decisao.custom.CustomDocuments;

/**
 * Customer and/or supplier, person (CPF) or company (CNPJ), with its addresses and
 * contacts (03 §4). The document is optional, unique and kept without punctuation.
 */
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "document" }, name = "partner_uni_document"),
        indexes = @Index(name = "idx_partner_name", columnList = "name"))
public class Partner extends CustomBaseModel {

    @Size(max = 50)
    public String code;

    // individual = PF (CPF), company = PJ (CNPJ)
    @NotNull
    @Pattern(regexp = "individual|company")
    public String personType;

    public String document;

    // Name or legal name
    @NotBlank
    @Size(max = 255)
    public String name;

    @Size(max = 255)
    public String tradeName;

    @Size(max = 30)
    public String stateRegistration;

    @NotNull
    @Pattern(regexp = "contributor|exempt|non_contributor")
    public String ieIndicator = "non_contributor";

    @Size(max = 30)
    public String municipalRegistration;

    @Past
    public LocalDate birthDate;

    @Email
    @Size(max = 255)
    public String email;

    @Size(max = 20)
    public String phone;

    @Size(max = 20)
    public String mobile;

    @Size(max = 20)
    public String whatsapp;

    @NotNull
    public Boolean isCustomer = true;

    @NotNull
    public Boolean isSupplier = false;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal creditLimit = BigDecimal.ZERO;

    public UUID defaultPaymentTermId;

    @Size(max = 5000)
    public String notes;

    @NotNull
    @JdbcTypeCode(SqlTypes.ARRAY)
    public List<@NotBlank @Size(max = 50) String> tags = new ArrayList<>();

    @NotNull
    public Boolean active = true;

    // Items without id are created, missing ones are deleted (04 §5)
    @JoinColumn(name = "partnerId", foreignKey = @ForeignKey(name = "partner_fk_address"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("isDefault desc, id")
    @AuditJoinTable(name = "partner_address_link_rev")
    @Valid
    @Size(max = 50)
    public List<PartnerAddress> addresses = new ArrayList<>();

    @JoinColumn(name = "partnerId", foreignKey = @ForeignKey(name = "partner_fk_contact"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("id")
    @AuditJoinTable(name = "partner_contact_link_rev")
    @Valid
    @Size(max = 50)
    public List<PartnerContact> contacts = new ArrayList<>();

    public void setDocument(String document) {
        this.document = CustomDocuments.digits(document);
    }

    public void setEmail(String email) {
        this.email = email == null || email.isBlank() ? null : email.trim().toLowerCase(Locale.ROOT);
    }

    public void setTags(List<String> tags) {
        this.tags = tags == null ? new ArrayList<>() : new ArrayList<>(tags);
    }
}
