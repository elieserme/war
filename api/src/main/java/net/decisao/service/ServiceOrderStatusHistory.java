package net.decisao.service;

import java.time.Instant;
import java.util.UUID;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;

// A change of status of a service order, immutable (03 §9); not audited, as it is the history
@Entity
@Table(indexes = @Index(name = "idx_service_order_status_history", columnList = "serviceOrderId,changedAt"))
public class ServiceOrderStatusHistory extends PanacheEntityBase {

    @Id
    public UUID id = UuidCreator.getTimeOrderedEpoch();

    public Instant createdAt = Instant.now();

    public UUID createdBy;

    public UUID serviceOrderId;

    public String fromStatus;

    public String toStatus;

    public String notes;

    public Instant changedAt = Instant.now();
}
