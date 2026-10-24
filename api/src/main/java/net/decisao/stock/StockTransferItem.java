package net.decisao.stock;

import java.math.BigDecimal;
import java.util.UUID;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotNull;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(indexes = @Index(name = "idx_stock_transfer_item_transfer", columnList = "transferId"))
public class StockTransferItem extends CustomBaseModel {

    @NotNull
    public UUID productId;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 11, fraction = 4)
    public BigDecimal quantity;
}
