package net.decisao.custom;

import io.quarkus.scheduler.Scheduled;
import io.quarkus.scheduler.ScheduledExecution;
import jakarta.inject.Inject;
import jakarta.inject.Singleton;

// Skips scheduled jobs until CustomTenantSchemas has migrated the schemas at startup
@Singleton
public class CustomMigrationPending implements Scheduled.SkipPredicate {

    @Inject
    CustomTenantSchemas schemas;

    @Override
    public boolean test(ScheduledExecution execution) {
        return !schemas.migrated();
    }
}
