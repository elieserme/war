package net.decisao.custom;

import jakarta.persistence.*;
import org.hibernate.envers.RevisionEntity;
import org.hibernate.envers.RevisionNumber;
import org.hibernate.envers.RevisionTimestamp;
import java.util.UUID;
import org.hibernate.annotations.UuidGenerator;

@Entity(name = "CustomRevisionEntity")
@Table(name = "rev", indexes = {
        @Index(name = "idx_user_id", columnList = "userId")
})
@RevisionEntity(CustomRevisionEntityListener.class)
public class CustomRevisionEntity {

    @Id 
    @UuidGenerator(style = UuidGenerator.Style.VERSION_7)
    public UUID id;

    @RevisionNumber  
    public long revNum;

    @RevisionTimestamp
    public long timestamp;

    public UUID userId;

    public UUID getUserId() {
        return userId;
    }

    public void setUserId(UUID userId) {
        this.userId = userId;
    }

}