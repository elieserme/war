package net.decisao.category;

import java.text.Normalizer;
import java.util.Locale;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonIgnore;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import net.decisao.storage.Images;
import org.hibernate.envers.Audited;

// Product category, in a tree of at most 3 levels, with an image (03 §5)
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "slug" }, name = "product_category_uni_slug"),
        indexes = @Index(name = "idx_product_category_parent", columnList = "parentId"))
public class ProductCategory extends CustomBaseModel {

    public UUID parentId;

    @NotBlank
    @Size(max = 255)
    public String name;

    // From the name when not given: 'Peças e Acessórios' -> 'pecas-e-acessorios'
    @Size(max = 255)
    @Pattern(regexp = "[a-z0-9]+(-[a-z0-9]+)*", message = "Use letras minúsculas, números e hífens.")
    public String slug;

    @Size(max = 5000)
    public String description;

    // Set by PUT/DELETE /{id}/image
    @JsonIgnore
    public String imagePath;

    @NotNull
    public Integer sortOrder = 0;

    @NotNull
    public Boolean active = true;

    public String getImageUrl() {
        return Images.urlOf(imagePath);
    }

    public String getImageThumbUrl() {
        return Images.thumbnailUrlOf(imagePath);
    }

    public static String slugOf(String text) {
        String plain = Normalizer.normalize(text, Normalizer.Form.NFD).replaceAll("\\p{M}", "");
        return plain.toLowerCase(Locale.ROOT).replaceAll("[^a-z0-9]+", "-").replaceAll("(^-|-$)", "");
    }
}
