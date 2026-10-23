package net.decisao.auth;

import io.smallrye.common.annotation.RunOnVirtualThread;
import io.smallrye.jwt.build.Jwt;
import org.eclipse.microprofile.config.inject.ConfigProperty;
import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.elytron.security.common.BcryptUtil;
import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.annotation.security.PermitAll;
import jakarta.inject.Inject;
import jakarta.validation.Valid;
import jakarta.validation.constraints.Email;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import java.util.Arrays;
import java.util.HashSet;
import java.util.Optional;

import net.decisao.custom.CustomTenantSchemas;

// import io.quarkus.logging.Log;

@Path("/v1/auth")
@Tag(name = "AuthResourceV1", description = "Authentication endpoints")
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)  
@RunOnVirtualThread
public class AuthResourceV1 {

    @ConfigProperty(name = "mp.jwt.verify.issuer")
    String issuer;

    @Inject
    CustomTenantSchemas tenantSchemas;

    record SignInRequest(@NotNull String email, @NotNull String password) {

        @Override
        public String toString() {
            return "SignInRequest{" +
                    "email='" + email + '\'' +
                    ", password='*********'" +
                    '}';
        }
    }

    record SignUpRequest(@NotNull @Email String email, @NotNull String password, @NotNull String roles,
            @NotNull String name, @NotNull @Pattern(regexp = "[0-9A-Za-z]{11,14}") String cpfCnpj) {
    }

    @RegisterForReflection
    record MessageResponse(String message) {
    }

    @RegisterForReflection
    record SignUpResponse(String email, String roles) {
    }

    @RegisterForReflection
    record TokenResponse(String token, String expiresIn) {
    }

    private String generateJwtToken(final User user) {

        // Log.info("Generating JWT token for user: " + user.id + ", issuer: " + issuer + ", tenant: "
        //         + user.company.id.toString() + ", roles: "
        //         + String.join(", ", Arrays.asList(user.roles.toUpperCase().split(",", -1))));

        return Jwt.issuer(issuer)
                .upn(user.id.toString())
                .groups(new HashSet<>(Arrays.asList(user.roles.split(", ", -1))))
                .expiresIn(3600)
                .claim("TenantId", user.company.id.toString())
                .sign();
    }

    @POST
    @Operation(summary = "Signin", description = "Login user and give a token")
    @PermitAll
    @Path("/signin")
    public Response signin(@Valid final SignInRequest signInRequest) {
        Optional<User> optionalUser = User.findByEmailOptional(signInRequest.email());
        if (optionalUser.isPresent()) {
            User user = optionalUser.get();
            if (BcryptUtil.matches(signInRequest.password(), user.password)) {
                final var token = generateJwtToken(user);
                return Response.ok().entity(new TokenResponse(token, "3600")).build();
            } else {
                return Response.status(Response.Status.UNAUTHORIZED)
                        .entity(new MessageResponse("Email ou senha inválidos")).build();
            }
        } else {
            return Response.status(Response.Status.UNAUTHORIZED).entity(new MessageResponse("Email ou senha inválidos"))
                    .build();
        }
    }

    @POST
    @Operation(summary = "SignUp", description = "Create a new user")
    @PermitAll
    @Path("/signup")
    public Response signup(@Valid final SignUpRequest signUpRequest) {
        if (Company.findByIdOptional(signUpRequest.cpfCnpj()).isPresent()) {
            return Response.status(Response.Status.CONFLICT)
                    .entity(new MessageResponse("Empresa já cadastrada")).build();
        }
        if (User.findByEmailOptional(signUpRequest.email()).isPresent()) {
            return Response.status(Response.Status.CONFLICT)
                    .entity(new MessageResponse("E-mail já cadastrado")).build();
        }
        // Schema first: if Flyway fails nothing is saved and the signup can be retried.
        // Outside the transaction, since Flyway commits on its own connections.
        tenantSchemas.migrate(signUpRequest.cpfCnpj());
        QuarkusTransaction.requiringNew().run(() -> User.add(signUpRequest.email(), signUpRequest.password(),
                signUpRequest.roles(), signUpRequest.name(), signUpRequest.cpfCnpj()));
        return Response.ok(new SignUpResponse(signUpRequest.email(), signUpRequest.roles())).build();
    }

}
