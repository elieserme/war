package e2e_test

import (
	"strings"
	"testing"
)

// GET /{r}/export?format=csv (04 §1): the filtered list as CSV, every page, without what the
// caller may not see
func TestTheListExportsAsCSV(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	unit := api.unitID(o, "UN")
	api.create(o, "/v1/products", M{"sku": "A1", "name": "=HYPERLINK(\"x\")", "unitId": unit, "salePrice": "12.5", "costPrice": "7"})
	api.create(o, "/v1/products", M{"sku": "B2", "name": "Cabo; USB", "unitId": unit, "salePrice": "3"})
	reply := api.get("/v1/products/export?format=csv&sort=sku", o)
	reply.Expect(200)
	truth(t, strings.HasPrefix(reply.ContentType(), "text/csv"), "a CSV", reply.ContentType())
	truth(t, strings.Contains(reply.Header.Get("Content-Disposition"), "attachment"), "a download")
	text := reply.Text()
	truth(t, strings.HasPrefix(text, "\uFEFF"), "with the BOM")
	lines := strings.Split(strings.TrimSuffix(strings.TrimPrefix(text, "\uFEFF"), "\r\n"), "\r\n")
	eq(t, len(lines), 3)
	header := strings.Split(lines[0], ";")
	truth(t, header[0] == "id" && strings.Contains(lines[0], ";sku;") && strings.Contains(lines[0], ";costPrice;"), "the fields", lines[0])
	// The formula is neutralized, the separator quoted, the decimal with a comma
	truth(t, strings.Contains(lines[1], ";A1;") && strings.Contains(lines[1], `"'=HYPERLINK(""x"")"`), "the formula", lines[1])
	truth(t, strings.Contains(lines[1], ";12,50;"), "the price with a comma", lines[1])
	truth(t, strings.Contains(lines[2], `;"Cabo; USB";`), "the separator quoted", lines[2])
	// The filters of the list apply
	filtered := api.get("/v1/products/export?format=csv&sku=B2", o)
	filtered.Expect(200)
	eq(t, strings.Count(filtered.Text(), "\r\n"), 2)
	// Without products.view_cost the cost stays empty
	cost := strings.Index(lines[0], "costPrice")
	truth(t, cost > 0, "a cost column")
	hidden := api.get("/v1/products/export?format=csv&sku=A1", seller)
	hidden.Expect(200)
	truth(t, !strings.Contains(hidden.Text(), "7,0000"), "the cost hidden", hidden.Text())
	api.get("/v1/products/export?format=pdf", o).Invalid("format")
}
