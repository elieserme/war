package e2e_test

// Two replicas of the API on one database, as docker-compose.prod.yml runs them behind Caddy

import (
	"context"
	"testing"
	"time"
)

// A change of access made on one replica applies at once on the other: the access cache
// (60 s) of every replica is cleared through Postgres (core.Accesses.Listen)
func TestAnAccessChangeReachesTheOtherReplica(t *testing.T) {
	one, two := start(t), start(t)
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	one.app.Accesses.Listen(ctx, one.app.DB)
	two.app.Accesses.Listen(ctx, two.app.DB)

	owner := one.signup("Loja A")
	seller := one.member(owner, "seller")
	member := one.memberID(owner, seller.Email)
	// The second replica caches the access of the seller
	two.get("/v1/colors", seller).Expect(200)

	one.put("/v1/users/"+member, M{"roleIds": A{one.roleID(owner, "seller")}, "status": "suspended"}, owner).Expect(200)
	deadline := time.Now().Add(5 * time.Second)
	for two.get("/v1/colors", seller).Status != 403 {
		if time.Now().After(deadline) {
			t.Fatal("the second replica still answers with the access it cached")
		}
		time.Sleep(20 * time.Millisecond)
	}
	two.get("/v1/colors", seller).Problem(403, "membership_inactive")
}
