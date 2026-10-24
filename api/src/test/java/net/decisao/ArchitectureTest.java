package net.decisao;

import static com.tngtech.archunit.lang.syntax.ArchRuleDefinition.classes;
import static com.tngtech.archunit.lang.syntax.ArchRuleDefinition.methods;
import static com.tngtech.archunit.lang.syntax.ArchRuleDefinition.noClasses;
import static com.tngtech.archunit.lang.syntax.ArchRuleDefinition.noMethods;

import java.util.concurrent.CompletionStage;

import com.tngtech.archunit.core.importer.ImportOption;
import com.tngtech.archunit.junit.AnalyzeClasses;
import com.tngtech.archunit.junit.ArchTest;
import com.tngtech.archunit.lang.ArchRule;

import io.quarkus.scheduler.Scheduled;
import io.smallrye.common.annotation.NonBlocking;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomPermissionAugmentor;

// Imperative code on virtual threads, no reactive programming (02 §3.2)
@AnalyzeClasses(packages = "net.decisao", importOptions = ImportOption.DoNotIncludeTests.class)
class ArchitectureTest {

    // The augmentor implements SecurityIdentityAugmentor, whose API returns Uni; its work runs blocking
    @ArchTest
    static final ArchRule noReactiveApis = noClasses()
            .that().doNotBelongToAnyOf(CustomPermissionAugmentor.class)
            .should().dependOnClassesThat().resideInAnyPackage("io.smallrye.mutiny..", "io.vertx.mutiny..",
                    "io.quarkus.hibernate.reactive..", "io.vertx.pgclient..", "org.hibernate.reactive..")
            .orShould().dependOnClassesThat().haveFullyQualifiedName("io.quarkus.mailer.reactive.ReactiveMailer")
            .orShould().dependOnClassesThat()
            .haveFullyQualifiedName("software.amazon.awssdk.services.s3.S3AsyncClient");

    @ArchTest
    static final ArchRule noAsyncResults = noMethods()
            .should().haveRawReturnType(CompletionStage.class)
            .orShould().haveRawReturnType(java.util.concurrent.CompletableFuture.class);

    @ArchTest
    static final ArchRule noNonBlockingMethods = noMethods().should().beAnnotatedWith(NonBlocking.class);

    @ArchTest
    static final ArchRule noNonBlockingClasses = noClasses().should().beAnnotatedWith(NonBlocking.class);

    // CustomBaseResource carries the annotation for the CRUD resources that extend it
    @ArchTest
    static final ArchRule resourcesOnVirtualThreads = classes()
            .that().areAnnotatedWith(Path.class).and().areNotAssignableTo(CustomBaseResource.class)
            .should().beAnnotatedWith(RunOnVirtualThread.class);

    @ArchTest
    static final ArchRule jobsOnVirtualThreads = methods()
            .that().areAnnotatedWith(Scheduled.class)
            .should().beAnnotatedWith(RunOnVirtualThread.class);
}
