package e2e_test

import (
	"context"
	"fmt"
	"strings"
	"testing"
	"time"

	"decisao/internal/core"
)

// The cleanup of the storage (02 §9.5): an unreferenced object older than a day goes; a
// referenced one, a recent one, one of a record in the trash and one of an unknown prefix stay;
// and a company whose files would mostly go is held back
func TestTheStorageCleanupDeletesOnlyOldOrphans(t *testing.T) {
	api := start(t)
	ctx := context.Background()
	storage := api.app.Images.Storage.(*core.MemoryStorage)
	old := time.Now().Add(-48 * time.Hour)
	o := api.signup("Loja A")
	unit := api.unitID(o, "UN")
	kept := api.create(o, "/v1/products", M{"sku": "K", "name": "Fica", "unitId": unit, "salePrice": "1"})
	api.send("PUT", "/v1/products/"+kept+"/image", upload("k.png"), o.Access).Expect(200)
	trashed := api.create(o, "/v1/products", M{"sku": "T", "name": "Lixeira", "unitId": unit, "salePrice": "1"})
	api.send("PUT", "/v1/products/"+trashed+"/image", upload("t.png"), o.Access).Expect(200)
	api.delete("/v1/products/"+trashed, o).Expect(204)
	put := func(key string, at time.Time) {
		storage.Put(ctx, key, []byte("x"), "image/png", "")
		storage.SetModified(key, at)
	}
	// Every image of the company so far is old: only references keep them
	for key := range storage.Objects {
		if strings.HasPrefix(key, o.CompanyID+"/") {
			storage.SetModified(key, old)
		}
	}
	orphan := o.CompanyID + "/products/orphan.png"
	recent := o.CompanyID + "/products/recent.png"
	unknown := "elsewhere/x.png"
	put(orphan, old)
	put(recent, time.Now())
	put(unknown, old)
	images := 0
	for key := range storage.Objects {
		if strings.HasPrefix(key, o.CompanyID+"/products/") && key != orphan && key != recent {
			images++
		}
	}
	eq(t, images, 4) // two images and their thumbnails
	report, ran, err := core.DeleteOrphans(ctx, api.app, time.Now())
	truth(t, err == nil && ran, "ran", err)
	_, found, _ := storage.Read(ctx, orphan)
	truth(t, !found, "the orphan went")
	for _, key := range []string{recent, unknown} {
		_, found, _ := storage.Read(ctx, key)
		truth(t, found, "kept", key)
	}
	after := 0
	for key := range storage.Objects {
		if strings.HasPrefix(key, o.CompanyID+"/products/") && key != recent {
			after++
		}
	}
	eq(t, after, 4) // the product's image and the one in the trash, with thumbnails
	truth(t, report.Deleted >= 1 && report.Unknown >= 1, "report", report)

	// A company whose files are almost all unreferenced: held back, nothing deleted
	b := api.signup("Loja B")
	for i := range 25 {
		put(fmt.Sprintf("%s/products/lost-%d.png", b.CompanyID, i), old)
	}
	report, _, err = core.DeleteOrphans(ctx, api.app, time.Now())
	truth(t, err == nil && report.Held >= 25, "held", report, err)
	_, found, _ = storage.Read(ctx, b.CompanyID+"/products/lost-0.png")
	truth(t, found, "held back")
}
