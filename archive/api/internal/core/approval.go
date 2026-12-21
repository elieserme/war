package core

import (
	"errors"
	"time"

	"github.com/golang-jwt/jwt/v5"
	"github.com/google/uuid"
)

// The manager's approval of a discount (04 §11.1): POST /v1/auth/verify-approval checks the
// e-mail and password of a member with sales.discount_override and answers a token of
// DiscountApprovalTTL ({JWT_AUDIENCE}/approval) naming the manager, the seller it was given to
// and the company. The seller sends it as approvalToken with the sale; it opens no route.

const DiscountApprovalTTL = 5 * time.Minute

// ApprovalClaims are who approved, for whom, in which company
type ApprovalClaims struct {
	Manager, Seller uuid.UUID
	Tenant          string
}

func (j *JWT) approvalAudience() string { return j.audience + "/approval" }

// IssueApproval signs the approval of a manager for a seller
func (j *JWT) IssueApproval(manager, seller uuid.UUID, tenant string, issued time.Time) (string, time.Time, error) {
	if j.private == nil {
		return "", time.Time{}, errors.New("no JWT private key")
	}
	expires := issued.Add(DiscountApprovalTTL)
	token := jwt.NewWithClaims(jwt.SigningMethodRS256, jwt.MapClaims{
		"iss": j.issuer, "aud": j.approvalAudience(), "sub": manager.String(), "for": seller.String(), "tid": tenant,
		"jti": NewID().String(), "iat": issued.Unix(), "nbf": issued.Unix(), "exp": expires.Unix(),
	})
	text, err := token.SignedString(j.private)
	return text, expires, err
}

// ValidateApproval is the claims of a valid approval, or the code of why it is not
func (j *JWT) ValidateApproval(text string) (*ApprovalClaims, string) {
	parsed, err := jwt.Parse(text, func(*jwt.Token) (any, error) { return j.public, nil },
		jwt.WithValidMethods([]string{"RS256"}), jwt.WithIssuer(j.issuer), jwt.WithAudience(j.approvalAudience()),
		jwt.WithLeeway(60*time.Second), jwt.WithExpirationRequired())
	if err != nil {
		if errors.Is(err, jwt.ErrTokenExpired) {
			return nil, "token_expired"
		}
		return nil, "token_invalid"
	}
	claims, _ := parsed.Claims.(jwt.MapClaims)
	sub, _ := claims["sub"].(string)
	seller, _ := claims["for"].(string)
	tenant, _ := claims["tid"].(string)
	manager, err1 := uuid.Parse(sub)
	forSeller, err2 := uuid.Parse(seller)
	if err1 != nil || err2 != nil || tenant == "" {
		return nil, "token_invalid"
	}
	return &ApprovalClaims{Manager: manager, Seller: forSeller, Tenant: tenant}, ""
}
