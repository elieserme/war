package net.decisao.purchase;

import org.junit.jupiter.api.BeforeEach;

import io.quarkus.test.common.DevServicesContext;
import io.quarkus.test.junit.QuarkusIntegrationTest;
import net.decisao.support.Api;

// The same checks against the packaged API: the jar, or the native binary with -Dnative (09 §2, layer B)
@QuarkusIntegrationTest
class PurchaseIT extends PurchaseTest {

    // Injected by Quarkus: the settings of the Dev Services the packaged API runs with
    DevServicesContext context;

    @BeforeEach
    void useDevServices() {
        Api.useDevServices(context);
    }
}
