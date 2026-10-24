package net.decisao.auth;

import java.time.Instant;
import java.util.List;
import java.util.UUID;

import io.quarkus.runtime.annotations.RegisterForReflection;
import net.decisao.storage.Images;

// Responses of /v1/auth (04 §3)
public final class AuthViews {

    private AuthViews() {
    }

    @RegisterForReflection
    public record UserView(UUID id, String name, String email, String phone, String locale, String avatarUrl,
            String avatarThumbUrl) {

        static UserView of(User user, Images images) {
            return new UserView(user.id, user.name, user.email, user.phone, user.locale, images.url(user.avatarPath),
                    images.thumbnailUrl(user.avatarPath));
        }
    }

    @RegisterForReflection
    public record CompanyView(String id, String cnpj, String legalName, String tradeName, String logoUrl,
            String logoThumbUrl) {

        public static CompanyView of(Company company, Images images) {
            return new CompanyView(company.id, company.id, company.legalName, company.tradeName,
                    images.url(company.logoPath), images.thumbnailUrl(company.logoPath));
        }
    }

    // A company the user can switch to; tenantId is the company id
    @RegisterForReflection
    public record CompanyAccess(String tenantId, String cnpj, String tradeName, List<String> roles) {
    }

    @RegisterForReflection
    public record AuthResponse(String accessToken, Instant accessTokenExpiresAt, String refreshToken,
            Instant refreshTokenExpiresAt, UserView user, CompanyView company, List<String> roles,
            List<String> permissions, List<CompanyAccess> companies) {
    }

    @RegisterForReflection
    public record MeResponse(UserView user, CompanyView company, List<String> roles, List<String> permissions,
            List<UUID> stores, List<CompanyAccess> companies) {
    }

    // A session is a refresh token family; current is the one of this access token
    @RegisterForReflection
    public record SessionView(UUID familyId, String companyId, String companyName, Instant startedAt,
            Instant lastUsedAt, Instant expiresAt, String userAgent, String ip, boolean current) {
    }

    @RegisterForReflection
    public record InvitationPreview(String companyName, String email, boolean hasAccount, Instant expiresAt) {
    }
}
