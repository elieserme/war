package net.decisao.finance;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// Cost center of the financial titles (03 §10)
@Entity
@Audited
public class CostCenter extends CustomBaseModel {

    @Size(max = 50)
    public String code;

    @NotBlank
    @Size(max = 255)
    public String name;

    @NotNull
    public Boolean active = true;
}
