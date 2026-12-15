package registers

import (
	"context"
	"fmt"
	"slices"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/util"
)

// Products and services of the catalog (03 §5), with their main image and a gallery.
// costPrice and averageCost are answered only with products.view_cost; averageCost is kept
// by the stock.

const ViewCost = "products.view_cost"

var (
	cost  = []core.Rule{core.DecimalMin("0", true), core.DigitsRule(11, 4)}
	price = []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)}
	size  = []core.Rule{core.DecimalMin("0", true), core.DigitsRule(8, 2)}
)

var Product = core.Spec{
	Entity:     "Product",
	Table:      "product",
	Permission: "products",
	Fields: []core.Field{
		core.F("kind", "kind", core.Text).With(core.NotNull, core.Pattern("product|service")).Or("product"),
		// Internal code, kept in upper case
		core.F("sku", "sku", core.Text).With(core.NotBlank, core.Max(60)).As(core.TrimUpper),
		// GTIN/EAN with 8, 12, 13 or 14 digits
		core.F("barcode", "barcode", core.Text).As(core.BlankNull),
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		core.F("description", "description", core.Text).With(core.Max(5000)),
		core.F("categoryId", "category_id", core.UUID),
		core.F("brandId", "brand_id", core.UUID),
		core.F("unitId", "unit_id", core.UUID).With(core.NotNull),
		// Set by PUT/DELETE /{id}/image
		core.F("imagePath", "image_path", core.Text).In(core.Hidden),
		// Last purchase cost; null in the answer without products.view_cost
		core.Dec("costPrice", "cost_price", 4).With(cost...).Or("0").Guard("products.view_cost"),
		// Kept by the stock
		core.Dec("averageCost", "average_cost", 4).In(core.ReadOnly).Or("0").Guard("products.view_cost"),
		core.Dec("salePrice", "sale_price", 2).With(price...).Value("0"),
		core.Dec("promoPrice", "promo_price", 2).With(price...),
		core.F("promoStartsAt", "promo_starts_at", core.InstantKind),
		core.F("promoEndsAt", "promo_ends_at", core.InstantKind),
		core.Dec("markupPercent", "markup_percent", 4).With(core.DigitsRule(3, 4)),
		// Services never control stock
		core.F("controlsStock", "controls_stock", core.Bool).Value(true),
		core.Dec("minStock", "min_stock", 4).With(cost...).Value("0"),
		core.Dec("maxStock", "max_stock", 4).With(cost...),
		core.Dec("weightKg", "weight_kg", 4).With(cost...),
		core.Dec("widthCm", "width_cm", 2).With(size...),
		core.Dec("heightCm", "height_cm", 2).With(size...),
		core.Dec("depthCm", "depth_cm", 2).With(size...),
		// Shelf or aisle
		core.F("location", "location", core.Text).With(core.Max(100)),
		// Tax data, for NF-e/NFC-e/NFS-e later
		core.F("ncm", "ncm", core.Text).With(core.Pattern("[0-9]{8}")),
		core.F("cest", "cest", core.Text).With(core.Pattern("[0-9]{7}")),
		core.F("cfopDefault", "cfop_default", core.Text).With(core.Pattern("[0-9]{4}")),
		core.F("origin", "origin", core.SmallInt).With(core.Min(0), core.MaxValue(8)).Value(0),
		core.F("cstCsosn", "cst_csosn", core.Text).With(core.Max(4)),
		// LC 116 code of a service
		// The código de tributação nacional of a service (6 digits of the national list, 11 §11.2)
		core.F("serviceCode", "service_code", core.Text).With(core.Max(10)),
		core.F("warrantyDays", "warranty_days", core.Int).With(core.Min(0)),
		core.F("allowFraction", "allow_fraction", core.Bool).Value(false),
		// none, serial (each unit has its serial number) or lot (lot with expiration date):
		// a tracked product moves its stock by lot or serial (04 §6.3)
		core.F("tracking", "tracking", core.Text).With(core.NotNull, core.Pattern("none|serial|lot")).Or("none"),
		core.F("tags", "tags", core.TextList).With(core.Elements(true, 50)).OrEmpty(),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"name", "sku", "barcode"},
	// categoryId includes the subcategories
	Extra: []string{"categoryId", "lowStock", "storeId"},
	Hooks: productHooks{},
}

// checkTracking: only a product that controls stock is tracked, a serial is a whole unit,
// and the tracking changes only while the product has no stock and no lot with a balance:
// the units already there would have no lot or serial
func checkTracking(tx *core.Tx, record, existing *core.Record) error {
	tracking, _ := record.Text("tracking")
	if kind, _ := record.Text("kind"); tracking == "" || kind == "service" {
		// A service is never tracked
		tracking = "none"
		record.Set("tracking", tracking)
	}
	if tracking != "none" && !record.Bool("controlsStock") {
		return core.Invalid("tracking", "Só um produto que controla estoque é rastreado por lote ou série.")
	}
	if tracking == "serial" && record.Bool("allowFraction") {
		return core.Invalid("tracking", "Um produto rastreado por série não vende fração.")
	}
	if existing == nil {
		return nil
	}
	before, _ := existing.Text("tracking")
	if before == "" {
		before = "none"
	}
	if before == tracking {
		return nil
	}
	var stocked bool
	if err := tx.Row(`select exists (select 1 from stock_balance where tenant_id = $1 and product_id = $2 and (quantity <> 0 or reserved_quantity <> 0))
		or exists (select 1 from stock_lot_balance where tenant_id = $1 and product_id = $2 and quantity <> 0)`,
		tx.Tenant, existing.Id()).Scan(&stocked); err != nil {
		return core.DBErr(err)
	}
	if stocked {
		return core.Invalid("tracking", "O rastreamento só muda com o estoque do produto zerado em todos os depósitos.")
	}
	return nil
}

// inCategory pushes " and category_id in (the category and every one below it)"
func inCategory(q *core.Query, category uuid.UUID) {
	q.Push(" and category_id in ")
	PushSubcategories(q, category)
}

type productHooks struct{ core.NoHooks }

func exists(tx *core.Tx, spec *core.Spec, id uuid.UUID) (bool, error) {
	return core.Exists(tx.Ctx(), tx, spec, id)
}

func (productHooks) Validate(tx *core.Tx, caller *core.Caller, record, existing *core.Record) error {
	if barcode, ok := record.Text("barcode"); ok && !core.IsValidGTIN(barcode) {
		return core.Invalid("barcode", "Código de barras (GTIN) inválido.")
	}
	unit, _ := record.UUIDOf("unitId")
	if found, err := exists(tx, &Unit, unit); err != nil {
		return err
	} else if !found {
		return core.Invalid("unitId", "Unidade não encontrada.")
	}
	if category, ok := record.UUIDOf("categoryId"); ok {
		if found, err := exists(tx, &Category, category); err != nil {
			return err
		} else if !found {
			return core.Invalid("categoryId", "Categoria não encontrada.")
		}
	}
	if brand, ok := record.UUIDOf("brandId"); ok {
		if found, err := exists(tx, &Brand, brand); err != nil {
			return err
		} else if !found {
			return core.Invalid("brandId", "Marca não encontrada.")
		}
	}
	starts, ok1 := record.Get("promoStartsAt").(time.Time)
	ends, ok2 := record.Get("promoEndsAt").(time.Time)
	if ok1 && ok2 && !ends.After(starts) {
		return core.Invalid("promoEndsAt", "O fim da promoção deve ser depois do início.")
	}
	maxStock, ok1 := record.DecimalOf("maxStock")
	minStock, ok2 := record.DecimalOf("minStock")
	if ok1 && ok2 && maxStock.LessThan(minStock) {
		return core.Invalid("maxStock", "O estoque máximo deve ser maior que o mínimo.")
	}
	if kind, _ := record.Text("kind"); kind == "service" {
		record.Set("controlsStock", false)
	}
	if err := checkTracking(tx, record, existing); err != nil {
		return err
	}
	if code, ok := record.Text("serviceCode"); ok {
		found, known := util.FindServiceCode(code)
		if !known {
			return core.Invalid("serviceCode", "Código de serviço fora da lista nacional da NFS-e (6 dígitos, como 14.01.01).")
		}
		record.Set("serviceCode", found.Code)
	}
	// Kept by the stock and by its own endpoints; the cost only with products.view_cost
	stored := func(name string) any {
		if existing == nil {
			return decimal.Zero
		}
		return existing.Get(name)
	}
	record.Set("averageCost", stored("averageCost"))
	if existing != nil {
		record.Set("imagePath", existing.Get("imagePath"))
	}
	if !caller.Can(ViewCost) || record.Get("costPrice") == nil {
		record.Set("costPrice", stored("costPrice"))
	}
	return nil
}

// The gallery goes with the product; its files stay for a restore (02 §9.5)
func (productHooks) BeforeDelete(tx *core.Tx, product *core.Record) error {
	gallery, err := core.Records(tx.Ctx(), tx, &Image, func(q *core.Query) {
		q.Push(" and product_id = ").Bind(product.Id())
	})
	if err != nil {
		return err
	}
	for _, image := range gallery {
		if err := core.Delete(tx, image); err != nil {
			return err
		}
	}
	return nil
}

func (productHooks) Present(ctx context.Context, app *core.App, caller *core.Caller, record *core.Record, view *core.Object) error {
	if !caller.Can(ViewCost) {
		view.Set("costPrice", nil)
		view.Set("averageCost", nil)
	}
	path := record.Get("imagePath")
	view.Set("imageUrl", app.Images.URLOf(ctx, path))
	view.Set("imageThumbUrl", app.Images.ThumbnailURLOf(ctx, path))
	return nil
}

// categoryId includes the subcategories; lowStock compares the stock (of the warehouses of
// storeId) to minStock
func (productHooks) Filter(origin core.Origin, q *core.Query) error {
	category, err := origin.UUIDParam("categoryId")
	if err != nil {
		return err
	}
	if category != nil {
		inCategory(q, *category)
	}
	if origin.Flag("lowStock") {
		store, err := origin.UUIDParam("storeId")
		if err != nil {
			return err
		}
		q.Push(" and controls_stock and coalesce((select sum(b.quantity) from stock_balance b where b.tenant_id = product.tenant_id and b.product_id = product.id")
		if store != nil {
			q.Push(" and b.warehouse_id in (select w.id from warehouse w where w.tenant_id = product.tenant_id and w.store_id = ").Bind(*store).Push(")")
		}
		q.Push("), 0) < min_stock")
	}
	return nil
}

// Image is an image of the gallery of a product; the main image is Product.imagePath
var Image = core.Spec{
	Entity:     "ProductImage",
	Table:      "product_image",
	Permission: "products",
	Fields: []core.Field{
		core.F("productId", "product_id", core.UUID).In(core.ReadOnly),
		core.F("path", "path", core.Text).In(core.Hidden),
		core.F("altText", "alt_text", core.Text).With(core.Max(255)),
		core.F("sortOrder", "sort_order", core.Int).Value(0),
	},
	Hooks: imageHooks{},
}

type imageHooks struct{ core.NoHooks }

func (imageHooks) Present(ctx context.Context, app *core.App, _ *core.Caller, record *core.Record, view *core.Object) error {
	path := record.Get("path")
	view.Set("url", app.Images.URLOf(ctx, path))
	view.Set("thumbUrl", app.Images.ThumbnailURLOf(ctx, path))
	return nil
}

type products struct{ app *core.App }

func (p products) requireProduct(ctx context.Context, tenant string, id uuid.UUID) error {
	found := false
	if err := p.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		found, err = core.Exists(ctx, q, &Product, id)
		return err
	}); err != nil {
		return err
	}
	if !found {
		return core.NotFound()
	}
	return nil
}

func (p products) galleryOf(ctx context.Context, caller *core.Caller, tenant string, id uuid.UUID) ([]any, error) {
	var images []*core.Record
	if err := p.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		images, err = core.Records(ctx, q, &Image, func(q *core.Query) {
			q.Push(" and product_id = ").Bind(id).Push(" order by sort_order, id")
		})
		return err
	}); err != nil {
		return nil, err
	}
	list := []any{}
	for _, image := range images {
		view, err := core.Present(ctx, p.app, caller, image)
		if err != nil {
			return nil, err
		}
		list = append(list, view)
	}
	return list, nil
}

// start authenticates, reads the id of the path (when named) and checks the permission
func (p products) start(c fiber.Ctx, action string, path ...string) (*core.Caller, string, []uuid.UUID, error) {
	caller, err := p.app.Authenticate(c)
	if err != nil {
		return nil, "", nil, err
	}
	var ids []uuid.UUID
	for _, name := range path {
		id, err := core.PathID(c, name)
		if err != nil {
			return nil, "", nil, err
		}
		ids = append(ids, id)
	}
	if err := caller.Require(Product.Action(action)); err != nil {
		return nil, "", nil, err
	}
	tenant, err := caller.Company()
	return caller, tenant, ids, err
}

// lookup is the product of a barcode or SKU (POS and scanner)
func (p products) lookup(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, _, err := p.start(c, "read")
	if err != nil {
		return err
	}
	raw, _ := core.OriginOf(c).Param("code")
	code := strings.TrimSpace(raw)
	if code == "" {
		return core.Invalid("code", "Informe o código de barras ou o SKU.")
	}
	var found []*core.Record
	if err := p.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		found, err = core.Records(ctx, q, &Product, func(q *core.Query) {
			q.Push(" and (barcode = ").Bind(code).Push(" or sku = ").Bind(strings.ToUpper(code)).
				Push(") order by barcode is null, barcode limit 1")
		})
		return err
	}); err != nil {
		return err
	}
	if len(found) == 0 {
		return core.NotFound()
	}
	view, err := core.Present(ctx, p.app, caller, found[0])
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

func (p products) image(remove bool) fiber.Handler {
	return func(c fiber.Ctx) error {
		ctx := c.Context()
		caller, err := p.app.Authenticate(c)
		if err != nil {
			return err
		}
		var data []byte
		if !remove {
			if data, _, err = core.Upload(c); err != nil {
				return err
			}
		}
		id, err := core.PathID(c, "id")
		if err != nil {
			return err
		}
		if err := caller.Require(Product.Action("update")); err != nil {
			return err
		}
		if err := core.ReplaceImage(ctx, p.app, caller, &Product, "imagePath", "products", id, data); err != nil {
			return err
		}
		if remove {
			return core.NoContent(c)
		}
		view, err := core.Answer(ctx, p.app, caller, &Product, id)
		if err != nil {
			return err
		}
		return core.OK(c, view)
	}
}

// gallery is the gallery of the product, in order
func (p products) gallery(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, ids, err := p.start(c, "read", "id")
	if err != nil {
		return err
	}
	if err := p.requireProduct(ctx, tenant, ids[0]); err != nil {
		return err
	}
	list, err := p.galleryOf(ctx, caller, tenant, ids[0])
	if err != nil {
		return err
	}
	return core.OK(c, list)
}

// addImage adds the image in the file field to the end of the gallery
func (p products) addImage(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := p.app.Authenticate(c)
	if err != nil {
		return err
	}
	data, fields, err := core.Upload(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tenant, err := caller.Allow(Product.Action("update"))
	if err != nil {
		return err
	}
	if err := p.requireProduct(ctx, tenant, id); err != nil {
		return err
	}
	var altText any
	if t := strings.TrimSpace(fields["altText"]); t != "" {
		altText = t
	}
	var errs core.Errors
	core.Check(&errs, "altText", altText, []core.Rule{core.Max(255)})
	if err := errs.Check(); err != nil {
		return err
	}
	imageID := core.NewID()
	err = p.app.Images.Replace(ctx, fmt.Sprintf("%s/products/%s/gallery", tenant, id), data, func(key *string) (*string, error) {
		tx, err := core.Begin(ctx, p.app, tenant, caller.UserID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		var last *int32
		if err := tx.Row("select max(sort_order) from product_image where tenant_id = $1 and product_id = $2", tx.Tenant, id).Scan(&last); err != nil {
			return nil, core.DBErr(err)
		}
		image := core.EmptyRecord(&Image)
		image.ID = &imageID
		image.Set("productId", id)
		if key != nil {
			image.Set("path", *key)
		} else {
			image.Set("path", nil)
		}
		image.Set("altText", altText)
		order := int64(0)
		if last != nil {
			order = int64(*last) + 1
		}
		image.Set("sortOrder", order)
		if err := core.Insert(tx, image); err != nil {
			return nil, err
		}
		return nil, tx.Commit()
	})
	if err != nil {
		return err
	}
	view, err := core.Answer(ctx, p.app, caller, &Image, imageID)
	if err != nil {
		return err
	}
	return core.Created(c, view, strings.TrimRight(core.OriginOf(c).URL(), "/")+"/"+imageID.String())
}

func (p products) removeImage(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, ids, err := p.start(c, "update", "id", "imageId")
	if err != nil {
		return err
	}
	id, imageID := ids[0], ids[1]
	err = p.app.Images.Replace(ctx, "", nil, func(*string) (*string, error) {
		tx, err := core.Begin(ctx, p.app, tenant, caller.UserID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		image, err := core.Find(ctx, tx, &Image, imageID, true)
		if err != nil {
			return nil, err
		}
		if image == nil {
			return nil, core.NotFound()
		}
		if product, ok := image.UUIDOf("productId"); !ok || product != id {
			return nil, core.NotFound()
		}
		if err := core.Delete(tx, image); err != nil {
			return nil, err
		}
		var path *string
		if s, ok := image.Text("path"); ok {
			path = &s
		}
		return path, tx.Commit()
	})
	if err != nil {
		return err
	}
	return core.NoContent(c)
}

type imageOrder struct {
	ImageIDs *[]uuid.UUID `json:"imageIds"`
}

// orderImages orders the gallery by the given image ids (all of them)
func (p products) orderImages(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := p.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var order imageOrder
	if err := body.Parse("order", &order); err != nil {
		return err
	}
	if order.ImageIDs == nil {
		return core.Invalid("imageIds", "não deve ser nulo")
	}
	wanted := *order.ImageIDs
	tenant, err := caller.Allow(Product.Action("update"))
	if err != nil {
		return err
	}
	// The product of another company, or none, is a 404 as in the other routes of the gallery
	if err := p.requireProduct(ctx, tenant, id); err != nil {
		return err
	}
	tx, err := core.Begin(ctx, p.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	images, err := core.Records(ctx, tx, &Image, func(q *core.Query) {
		q.Push(" and product_id = ").Bind(id).Push(" order by id for update")
	})
	if err != nil {
		return err
	}
	current := []uuid.UUID{}
	for _, image := range images {
		current = append(current, image.Id())
	}
	given := slices.Clone(wanted)
	compare := func(a, b uuid.UUID) int { return slices.Compare(a[:], b[:]) }
	slices.SortFunc(current, compare)
	slices.SortFunc(given, compare)
	if !slices.Equal(current, given) {
		return core.Invalid("imageIds", "Informe todas as imagens da galeria, uma vez cada.")
	}
	for _, image := range images {
		changed := image.Clone()
		changed.Set("sortOrder", int64(max(slices.Index(wanted, image.Id()), 0)))
		if err := core.Update(tx, image, changed); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	list, err := p.galleryOf(ctx, caller, tenant, id)
	if err != nil {
		return err
	}
	return core.OK(c, list)
}

// bulkPriceRequest: percent is price × (1 + value/100); fixed is price + value (value may be
// negative)
type bulkPriceRequest struct {
	ProductIDs *[]uuid.UUID     `json:"productIds"`
	CategoryID *uuid.UUID       `json:"categoryId"`
	Mode       *string          `json:"mode"`
	Value      *decimal.Decimal `json:"value"`
}

// bulkPrice changes the sale price of the given products or of a category
func (p products) bulkPrice(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := p.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request bulkPriceRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var errs core.Errors
	var mode any
	if request.Mode != nil {
		mode = *request.Mode
	}
	core.Check(&errs, "mode", mode, []core.Rule{core.NotNull, core.Pattern("percent|fixed")})
	if request.Value == nil {
		errs.Add("value", "não deve ser nulo")
	}
	if err := errs.Check(); err != nil {
		return err
	}
	if err := caller.Require(Product.Action("update")); err != nil {
		return err
	}
	byIDs := request.ProductIDs != nil && len(*request.ProductIDs) > 0
	if byIDs == (request.CategoryID != nil) {
		return core.Invalid("productIds", "Informe productIds ou categoryId.")
	}
	percent, value := *request.Mode == "percent", *request.Value
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, p.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	list, err := core.Records(ctx, tx, &Product, func(q *core.Query) {
		if byIDs {
			q.Push(" and id = any(").Bind(*request.ProductIDs).Push(")")
		} else {
			inCategory(q, *request.CategoryID)
		}
		q.Push(" order by id for update")
	})
	if err != nil {
		return err
	}
	changes := make([]*core.Record, len(list))
	for i, product := range list {
		price, _ := product.DecimalOf("salePrice")
		var next decimal.Decimal
		if percent {
			next = price.Mul(decimal.NewFromInt(1).Add(value.Shift(-2)))
		} else {
			next = price.Add(value)
		}
		if next.IsNegative() {
			sku, _ := product.Text("sku")
			return core.Invalid("value", fmt.Sprintf("O preço de %s ficaria negativo.", sku))
		}
		changed := product.Clone()
		// Half away from zero
		changed.Set("salePrice", next.Round(2))
		core.Keep(product, changed)
		changes[i] = changed
	}
	if err := core.WriteAll(tx, list, changes); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, core.Obj("updated", len(list)))
}

func productRoutes(app *core.App, e *core.Router) {
	p := products{app: app}
	g := e.Group("/v1/products")
	g.GET("/lookup", p.lookup)
	g.POST("/bulk-price", p.bulkPrice)
	g.PUT("/:id/image", p.image(false))
	g.DELETE("/:id/image", p.image(true))
	g.GET("/:id/images", p.gallery)
	g.POST("/:id/images", p.addImage)
	g.PUT("/:id/images/order", p.orderImages)
	g.DELETE("/:id/images/:imageId", p.removeImage)
	core.Routes(app, g, &Product)
}
