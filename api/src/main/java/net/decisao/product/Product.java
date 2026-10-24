package net.decisao.product;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.envers.Audited;
import org.hibernate.type.SqlTypes;

import com.fasterxml.jackson.annotation.JsonIgnore;
import com.fasterxml.jackson.annotation.JsonInclude;
import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import net.decisao.storage.Images;

/**
 * Product or service of the catalog (03 §5), with its main image; the gallery is
 * ProductImage. costPrice and averageCost are answered only with products.view_cost.
 */
@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "sku" }, name = "product_uni_sku"),
        @UniqueConstraint(columnNames = { "barcode" }, name = "product_uni_barcode") },
        indexes = {
                @Index(name = "idx_product_name", columnList = "name"),
                @Index(name = "idx_product_category", columnList = "categoryId") })
public class Product extends CustomBaseModel {

    @NotNull
    @Pattern(regexp = "product|service")
    public String kind = "product";

    // Internal code, kept in upper case
    @NotBlank
    @Size(max = 60)
    public String sku;

    // GTIN/EAN with 8, 12, 13 or 14 digits
    public String barcode;

    @NotBlank
    @Size(max = 255)
    public String name;

    @Size(max = 5000)
    public String description;

    public UUID categoryId;

    public UUID brandId;

    @NotNull
    public UUID unitId;

    // Set by PUT/DELETE /{id}/image
    @JsonIgnore
    public String imagePath;

    // Last purchase cost; null in the answer without products.view_cost
    @JsonInclude(JsonInclude.Include.ALWAYS)
    @DecimalMin("0")
    @Digits(integer = 11, fraction = 4)
    public BigDecimal costPrice = BigDecimal.ZERO;

    // Kept by the stock (F5): read only
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    @JsonInclude(JsonInclude.Include.ALWAYS)
    public BigDecimal averageCost = BigDecimal.ZERO;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal salePrice = BigDecimal.ZERO;

    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal promoPrice;

    public Instant promoStartsAt;

    public Instant promoEndsAt;

    @Digits(integer = 3, fraction = 4)
    public BigDecimal markupPercent;

    // Services never control stock
    @NotNull
    public Boolean controlsStock = true;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 11, fraction = 4)
    public BigDecimal minStock = BigDecimal.ZERO;

    @DecimalMin("0")
    @Digits(integer = 11, fraction = 4)
    public BigDecimal maxStock;

    @DecimalMin("0")
    @Digits(integer = 11, fraction = 4)
    public BigDecimal weightKg;

    @DecimalMin("0")
    @Digits(integer = 8, fraction = 2)
    public BigDecimal widthCm;

    @DecimalMin("0")
    @Digits(integer = 8, fraction = 2)
    public BigDecimal heightCm;

    @DecimalMin("0")
    @Digits(integer = 8, fraction = 2)
    public BigDecimal depthCm;

    // Shelf or aisle
    @Size(max = 100)
    public String location;

    // Tax data, for NF-e/NFC-e/NFS-e later
    @Pattern(regexp = "[0-9]{8}")
    public String ncm;

    @Pattern(regexp = "[0-9]{7}")
    public String cest;

    @Pattern(regexp = "[0-9]{4}")
    public String cfopDefault;

    @NotNull
    @Min(0)
    @Max(8)
    public Short origin = 0;

    @Size(max = 4)
    public String cstCsosn;

    // LC 116 code of a service
    @Size(max = 10)
    public String serviceCode;

    @Min(0)
    public Integer warrantyDays;

    @NotNull
    public Boolean allowFraction = false;

    @NotNull
    @JdbcTypeCode(SqlTypes.ARRAY)
    public List<@NotBlank @Size(max = 50) String> tags = new ArrayList<>();

    @NotNull
    public Boolean active = true;

    public String getImageUrl() {
        return Images.urlOf(imagePath);
    }

    public String getImageThumbUrl() {
        return Images.thumbnailUrlOf(imagePath);
    }

    public void setSku(String sku) {
        this.sku = sku == null ? null : sku.trim().toUpperCase(Locale.ROOT);
    }

    public void setBarcode(String barcode) {
        this.barcode = barcode == null || barcode.isBlank() ? null : barcode.trim();
    }

    public void setTags(List<String> tags) {
        this.tags = tags == null ? new ArrayList<>() : new ArrayList<>(tags);
    }
}
