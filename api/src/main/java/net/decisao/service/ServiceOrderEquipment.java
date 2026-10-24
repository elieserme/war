package net.decisao.service;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// An equipment left for the service (03 §9)
@Entity
@Audited
@Table(indexes = @Index(name = "idx_service_order_equipment_order", columnList = "serviceOrderId"))
public class ServiceOrderEquipment extends CustomBaseModel {

    // Notebook, Celular, Ar-condicionado...
    @NotBlank
    @Size(max = 100)
    public String equipmentType;

    @Size(max = 100)
    public String brand;

    @Size(max = 100)
    public String model;

    @Size(max = 100)
    public String serialNumber;

    @Size(max = 20)
    public String imei;

    // "carregador, capa"
    @Size(max = 1000)
    public String accessories;

    // Condition when it came in
    @Size(max = 1000)
    public String condition;

    // Unlock password or pattern: shown only to the technician (and view_all)
    @Size(max = 255)
    public String passwordHint;

    @Size(max = 5000)
    public String notes;
}
