package net.decisao.auth;

import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;
import org.jboss.resteasy.reactive.RestForm;
import org.jboss.resteasy.reactive.multipart.FileUpload;

import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import net.decisao.auth.AuthViews.CompanyView;
import net.decisao.custom.CustomPermissions;
import net.decisao.storage.Images;

/**
 * The company of the token (04 §4). Company lives in public, so CustomTenantResolver
 * resolves public for this path: the Envers revision of a Company goes to public.rev.
 */
@Path("/v1/companies/current")
@Tag(name = "Companies (v1)", description = "The current company")
@Authenticated
@RunOnVirtualThread
@Produces(MediaType.APPLICATION_JSON)
public class CompanyResourceV1 {

    @Inject
    SecurityIdentity identity;

    @Inject
    JsonWebToken jwt;

    @Inject
    Images images;

    @PUT
    @Operation(summary = "Update logo", description = "Set the company logo from an image in the file field")
    @Path("/logo")
    @Consumes(MediaType.MULTIPART_FORM_DATA)
    public CompanyView updateLogo(@RestForm("file") FileUpload file) {
        CustomPermissions.require(identity, "company.update");
        replaceLogo(AuthResourceV1.requireFile(file));
        return CompanyView.of(Company.findById(companyId()), images);
    }

    @DELETE
    @Operation(summary = "Remove logo", description = "Remove the company logo")
    @Path("/logo")
    public Response removeLogo() {
        CustomPermissions.require(identity, "company.update");
        replaceLogo(null);
        return Response.noContent().build();
    }

    private void replaceLogo(FileUpload file) {
        String companyId = companyId();
        images.replace(companyId + "/company/logo", file, key -> {
            Company company = Company.findById(companyId);
            String previous = company.logoPath;
            company.logoPath = key;
            return previous;
        });
    }

    private String companyId() {
        return jwt.getClaim("tid");
    }
}
