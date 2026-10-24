package net.decisao.product;

import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonIgnore;

import jakarta.persistence.*;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import net.decisao.storage.Images;
import org.hibernate.envers.Audited;

// An image of the gallery of a product; the main image is Product.imagePath (03 §5)
@Entity
@Audited
@Table(indexes = @Index(name = "idx_product_image_product", columnList = "productId"))
public class ProductImage extends CustomBaseModel {

    public UUID productId;

    @JsonIgnore
    public String path;

    @Size(max = 255)
    public String altText;

    public Integer sortOrder = 0;

    public String getUrl() {
        return Images.urlOf(path);
    }

    public String getThumbUrl() {
        return Images.thumbnailUrlOf(path);
    }
}
