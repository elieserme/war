package registers

import (
	"context"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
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
		core.Dec("costPrice", "cost_price", 4).With(cost...).Or("0"),
		// Kept by the stock
		core.Dec("averageCost", "average_cost", 4).In(core.ReadOnly).Or("0"),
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
		core.F("serviceCode", "service_code", core.Text).With(core.Max(10)),
		core.F("warrantyDays", "warranty_days", core.Int).With(core.Min(0)),
		core.F("allowFraction", "allow_fraction", core.Bool).Value(false),
		core.F("tags", "tags", core.TextList).With(core.Elements(true, 50)).OrEmpty(),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"name", "sku", "barcode"},
	// categoryId includes the subcategories
	Extra: []string{"categoryId", "lowStock", "storeId"},
	Hooks: productHooks{},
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

func (productHooks) Present(app *core.App, caller *core.Caller, record *core.Record, view *core.Object) error {
	if !caller.Can(ViewCost) {
		view.Set("costPrice", nil)
		view.Set("averageCost", nil)
	}
	path := record.Get("imagePath")
	view.Set("imageUrl", app.Images.URLOf(path))
	view.Set("imageThumbUrl", app.Images.ThumbnailURLOf(path))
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
		q.Push(" and controls_stock and coalesce((select sum(b.quantity) from stock_balance b where b.product_id = product.id")
		if store != nil {
			q.Push(" and b.warehouse_id in (select w.id from warehouse w where w.store_id = ").Bind(*store).Push(")")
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

func (imageHooks) Present(app *core.App, _ *core.Caller, record *core.Record, view *core.Object) error {
	path := record.Get("path")
	view.Set("url", app.Images.URLOf(path))
	view.Set("thumbUrl", app.Images.ThumbnailURLOf(path))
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
		view, err := core.Present(p.app, caller, image)
		if err != nil {
			return nil, err
		}
		list = append(list, view)
	}
	return list, nil
}

type codeInput struct {
	Code string `query:"code" required:"true" minLength:"1" doc:"O código de barras ou o SKU"`
}

// lookup is the product of a barcode or SKU (POS and scanner)
func (p products) lookup(ctx context.Context, in *codeInput) (*core.Raw, error) {
	code := strings.TrimSpace(in.Code)
	if code == "" {
		return nil, core.Invalid("query.code", "Informe o código de barras ou o SKU.")
	}
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	var found []*core.Record
	if err := p.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		found, err = core.Records(ctx, q, &Product, func(q *core.Query) {
			q.Push(" and (barcode = ").Bind(code).Push(" or sku = ").Bind(strings.ToUpper(code)).
				Push(") order by barcode is null, barcode limit 1")
		})
		return err
	}); err != nil {
		return nil, err
	}
	if len(found) == 0 {
		return nil, core.NotFound()
	}
	view, err := core.Present(p.app, caller, found[0])
	if err != nil {
		return nil, err
	}
	return core.Reply(view), nil
}

// gallery is the gallery of the product, in order
func (p products) gallery(ctx context.Context, in *core.ID) (*core.Raw, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	if err := p.requireProduct(ctx, tenant, in.ID); err != nil {
		return nil, err
	}
	list, err := p.galleryOf(ctx, caller, tenant, in.ID)
	if err != nil {
		return nil, err
	}
	return core.Reply(list), nil
}

// addImage adds the image in the file field to the end of the gallery
func (p products) addImage(ctx context.Context, in *core.UploadInput) (*core.CreatedJSON, error) {
	data, fields, err := in.File()
	if err != nil {
		return nil, err
	}
	id := in.ID.ID
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	if err := p.requireProduct(ctx, tenant, id); err != nil {
		return nil, err
	}
	var altText any
	if t := strings.TrimSpace(fields["altText"]); t != "" {
		altText = t
	}
	var errs core.Errors
	core.Check(&errs, "altText", altText, []core.Rule{core.Max(255)})
	if err := errs.Check(); err != nil {
		return nil, err
	}
	imageID := core.NewID()
	err = p.app.Images.Replace(ctx, fmt.Sprintf("%s/products/%s/gallery", tenant, id), data, func(key *string) (*string, error) {
		tx, err := core.Begin(ctx, p.app, tenant, caller.UserID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		var last *int32
		if err := tx.Row("select max(sort_order) from product_image where product_id = $1", id).Scan(&last); err != nil {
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
		return nil, err
	}
	view, err := core.Answer(ctx, p.app, caller, &Image, imageID)
	if err != nil {
		return nil, err
	}
	return core.NewCreatedJSON(view, strings.TrimRight(core.OriginFrom(ctx).URL(), "/")+"/"+imageID.String()), nil
}

type imageInput struct {
	core.ID
	ImageID uuid.UUID `path:"imageId" doc:"O id da imagem"`
}

func (p products) removeImage(ctx context.Context, in *imageInput) (*struct{}, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	id, imageID := in.ID.ID, in.ImageID
	return nil, p.app.Images.Replace(ctx, "", nil, func(*string) (*string, error) {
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
}

type orderInput struct {
	core.ID
	Body struct {
		ImageIDs []uuid.UUID `json:"imageIds" doc:"Todas as imagens da galeria, uma vez cada, na ordem"`
	}
}

// orderImages orders the gallery by the given image ids (all of them)
func (p products) orderImages(ctx context.Context, in *orderInput) (*core.Raw, error) {
	id, wanted := in.ID.ID, in.Body.ImageIDs
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	// The product of another company, or none, is a 404 as in the other routes of the gallery
	if err := p.requireProduct(ctx, tenant, id); err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, p.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	images, err := core.Records(ctx, tx, &Image, func(q *core.Query) {
		q.Push(" and product_id = ").Bind(id).Push(" for update")
	})
	if err != nil {
		return nil, err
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
		return nil, core.Invalid("imageIds", "Informe todas as imagens da galeria, uma vez cada.")
	}
	for _, image := range images {
		changed := image.Clone()
		changed.Set("sortOrder", int64(max(slices.Index(wanted, image.Id()), 0)))
		if err := core.Update(tx, image, changed); err != nil {
			return nil, err
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	list, err := p.galleryOf(ctx, caller, tenant, id)
	if err != nil {
		return nil, err
	}
	return core.Reply(list), nil
}

// bulkPriceInput: percent is price × (1 + value/100); fixed is price + value (value may be
// negative)
type bulkPriceInput struct {
	Body struct {
		ProductIDs []uuid.UUID     `json:"productIds,omitempty" doc:"Os produtos; ou categoryId"`
		CategoryID *uuid.UUID      `json:"categoryId,omitempty" nullable:"true" doc:"Os produtos da categoria e das de baixo; ou productIds"`
		Mode       string          `json:"mode" enum:"percent,fixed" doc:"percent: preço × (1 + value/100); fixed: preço + value"`
		Value      decimal.Decimal `json:"value" doc:"Pode ser negativo"`
	}
}

// Updated is how many records an operation changed
type Updated struct {
	Updated int `json:"updated"`
}

// bulkPrice changes the sale price of the given products or of a category
func (p products) bulkPrice(ctx context.Context, in *bulkPriceInput) (*core.Out[Updated], error) {
	request := in.Body
	byIDs := len(request.ProductIDs) > 0
	if byIDs == (request.CategoryID != nil) {
		return nil, core.Invalid("productIds", "Informe productIds ou categoryId.")
	}
	percent, value := request.Mode == "percent", request.Value
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, p.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	list, err := core.Records(ctx, tx, &Product, func(q *core.Query) {
		if byIDs {
			q.Push(" and id = any(").Bind(request.ProductIDs).Push(")")
		} else {
			inCategory(q, *request.CategoryID)
		}
		q.Push(" order by sku for update")
	})
	if err != nil {
		return nil, err
	}
	for _, product := range list {
		price, _ := product.DecimalOf("salePrice")
		var next decimal.Decimal
		if percent {
			next = price.Mul(decimal.NewFromInt(1).Add(value.Shift(-2)))
		} else {
			next = price.Add(value)
		}
		if next.IsNegative() {
			sku, _ := product.Text("sku")
			return nil, core.Invalid("value", fmt.Sprintf("O preço de %s ficaria negativo.", sku))
		}
		changed := product.Clone()
		// Half away from zero
		changed.Set("salePrice", next.Round(2))
		if err := core.Update(tx, product, changed); err != nil {
			return nil, err
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return core.Typed(Updated{Updated: len(list)}), nil
}

func productRoutes(app *core.App, api huma.API) {
	p := products{app: app}
	const base = "/v1/products"
	const tag = "Products"
	update := core.Auth(Product.Action("update"))
	huma.Register(api, core.Op(http.MethodGet, base+"/lookup", "lookup-products", tag,
		"O produto de um código de barras ou SKU (PDV e leitor)", core.Auth(Product.Action("read")),
		core.Answers(http.StatusNotFound), core.Responds(http.StatusOK, core.Ref(api, &Product))), p.lookup)
	huma.Register(api, core.Op(http.MethodPost, base+"/bulk-price", "bulk-price-products", tag,
		"Muda o preço de venda dos produtos dados ou de uma categoria", update), p.bulkPrice)
	core.ImageRoutes(api, app, &Product, base, "imagePath", "products")
	image := core.Ref(api, &Image)
	huma.Register(api, core.Op(http.MethodGet, base+"/{id}/images", "list-images-products", tag,
		"A galeria do produto, em ordem", core.Auth(Product.Action("read")), core.Answers(http.StatusNotFound),
		core.Responds(http.StatusOK, core.ListOf(image))), p.gallery)
	core.RegisterUpload(api, core.Op(http.MethodPost, base+"/{id}/images", "add-images-products", tag,
		"Põe a imagem do campo file no fim da galeria", update, core.Answers(http.StatusNotFound),
		core.Responds(http.StatusCreated, image)), p.addImage, "altText")
	huma.Register(api, core.Op(http.MethodPut, base+"/{id}/images/order", "order-images-products", tag,
		"Ordena a galeria pelos ids das imagens (todas)", update, core.Answers(http.StatusNotFound),
		core.Responds(http.StatusOK, core.ListOf(image))), p.orderImages)
	huma.Register(api, core.Op(http.MethodDelete, base+"/{id}/images/{imageId}", "delete-images-products", tag,
		"Remove a imagem da galeria", update, core.Answers(http.StatusNotFound),
		func(op *huma.Operation) { op.DefaultStatus = http.StatusNoContent }), p.removeImage)
	core.Routes(app, api, base, &Product)
}
