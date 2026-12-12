package registers

import (
	"context"
	"encoding/json"
	"fmt"
	"strconv"
	"strings"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// Product categories in a tree with an image (03 §5), and how sales are paid: payment
// methods and payment terms (03 §8).

// 03 §5: at most 3 levels
const maxDepth = 3

var Category = core.Spec{
	Entity:     "ProductCategory",
	Table:      "product_category",
	Permission: "categories",
	Fields: []core.Field{
		core.F("parentId", "parent_id", core.UUID),
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		// From the name when not given: 'Peças e Acessórios' -> 'pecas-e-acessorios'
		core.F("slug", "slug", core.Text).With(core.Max(255),
			core.PatternMsg("[a-z0-9]+(-[a-z0-9]+)*", "Use letras minúsculas, números e hífens.")).As(core.BlankNull),
		core.F("description", "description", core.Text).With(core.Max(5000)),
		// Set by PUT/DELETE /{id}/image
		core.F("imagePath", "image_path", core.Text).In(core.Hidden),
		core.F("sortOrder", "sort_order", core.Int).Value(0),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"name", "slug"},
	Hooks:  categoryHooks{},
}

// fold is the letter without its accent, the rest as it is
func fold(c rune) rune {
	switch c {
	case 'á', 'à', 'â', 'ã', 'ä', 'å':
		return 'a'
	case 'é', 'è', 'ê', 'ë':
		return 'e'
	case 'í', 'ì', 'î', 'ï':
		return 'i'
	case 'ó', 'ò', 'ô', 'õ', 'ö':
		return 'o'
	case 'ú', 'ù', 'û', 'ü':
		return 'u'
	case 'ç':
		return 'c'
	case 'ñ':
		return 'n'
	case 'ý', 'ÿ':
		return 'y'
	}
	return c
}

func SlugOf(text string) string {
	plain := strings.Map(fold, strings.ToLower(text))
	parts := strings.FieldsFunc(plain, func(c rune) bool {
		return !(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9')
	})
	return strings.Join(parts, "-")
}

type jsonNumber = json.Number

func parentOf(tx *core.Tx, id uuid.UUID) (*uuid.UUID, error) {
	var parent *uuid.UUID
	err := tx.Row("select parent_id from product_category where tenant_id = $1 and id = $2", tx.Tenant, id).Scan(&parent)
	if core.IsNoRows(err) {
		return nil, nil
	}
	return parent, core.DBErr(err)
}

// height is the levels of the subtree of a category (1 = no children)
func height(tx *core.Tx, id uuid.UUID) (int, error) {
	var levels *int32
	err := tx.Row(`with recursive below (id, level) as (
			select id, 1 from product_category where tenant_id = $1 and id = $2
			union all
			select c.id, b.level + 1 from product_category c join below b on c.parent_id = b.id
			where c.tenant_id = $1 and b.level < 50
		) select max(level) from below`, tx.Tenant, id).Scan(&levels)
	if err != nil {
		return 0, core.DBErr(err)
	}
	if levels == nil || *levels < 1 {
		return 1, nil
	}
	return int(*levels), nil
}

// PushSubcategories pushes "(the ids of the category and of every category below it)"
func PushSubcategories(q *core.Query, category uuid.UUID) {
	q.Push("(with recursive tree (id) as (select id from product_category where tenant_id = ").BindTenant().
		Push(" and id = ").Bind(category).
		Push(" union select c.id from product_category c join tree t on c.parent_id = t.id where c.tenant_id = ").BindTenant().
		Push(") select id from tree)")
}

type categoryHooks struct{ core.NoHooks }

func (categoryHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if _, ok := record.Text("slug"); !ok {
		n, _ := record.Text("name")
		record.Set("slug", SlugOf(n))
	}
	parent, ok := record.UUIDOf("parentId")
	if !ok {
		return nil
	}
	found, err := core.Exists(tx.Ctx(), tx, &Category, parent)
	if err != nil {
		return err
	}
	if !found {
		return core.Invalid("parentId", "Categoria pai não encontrada.")
	}
	// The levels below the category count too when it moves
	below := 0
	if record.ID != nil && existing != nil {
		h, err := height(tx, *record.ID)
		if err != nil {
			return err
		}
		below = h - 1
	}
	limit := max(maxDepth-below, 0)
	depth := 1
	for each := &parent; each != nil; {
		if record.ID != nil && *each == *record.ID {
			return core.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.")
		}
		depth++
		if depth > limit {
			return core.Invalid("parentId", fmt.Sprintf("Máximo de %d níveis.", limit))
		}
		if each, err = parentOf(tx, *each); err != nil {
			return err
		}
	}
	return nil
}

func (categoryHooks) Present(ctx context.Context, app *core.App, _ *core.Caller, record *core.Record, view *core.Object) error {
	path := record.Get("imagePath")
	view.Set("imageUrl", app.Images.URLOf(ctx, path))
	view.Set("imageThumbUrl", app.Images.ThumbnailURLOf(ctx, path))
	return nil
}

type node struct {
	id     uuid.UUID
	parent *uuid.UUID
	data   any
}

// buildTree builds {data, children} in O(N) time with a visited guard against malformed cycles;
// any node whose parent is missing becomes a root.
func buildTree(nodes []node, _ *uuid.UUID) []any {
	known := make(map[uuid.UUID]bool, len(nodes))
	for _, n := range nodes {
		known[n.id] = true
	}
	byParent := make(map[uuid.UUID][]node)
	var roots []node
	for _, n := range nodes {
		if n.parent == nil || !known[*n.parent] {
			roots = append(roots, n)
		} else {
			byParent[*n.parent] = append(byParent[*n.parent], n)
		}
	}
	visited := make(map[uuid.UUID]bool, len(nodes))
	var walk func([]node) []any
	walk = func(list []node) []any {
		out := make([]any, 0, len(list))
		for _, n := range list {
			if visited[n.id] {
				continue
			}
			visited[n.id] = true
			out = append(out, core.Obj("data", n.data, "children", walk(byParent[n.id])))
		}
		return out
	}
	return walk(roots)
}

func catalogRoutes(app *core.App, e *core.Router) {
	g := e.Group("/v1/product-categories")
	// Every category, as a tree ordered by sortOrder and name
	g.GET("/tree", func(c fiber.Ctx) error {
		ctx := c.Context()
		caller, tenant, err := app.Start(c, Category.Action("read"))
		if err != nil {
			return err
		}
		var records []*core.Record
		if err := app.DB.Read(ctx, tenant, func(q core.Querier) error {
			records, err = core.Records(ctx, q, &Category, func(q *core.Query) { q.Push(" order by sort_order, name, id") })
			return err
		}); err != nil {
			return err
		}
		var nodes []node
		for _, r := range records {
			view, err := core.Present(ctx, app, caller, r)
			if err != nil {
				return err
			}
			var parent *uuid.UUID
			if p, ok := r.UUIDOf("parentId"); ok {
				parent = &p
			}
			nodes = append(nodes, node{id: r.Id(), parent: parent, data: view})
		}
		return core.OK(c, buildTree(nodes, nil))
	})
	imageRoutes(app, g, &Category, "categories")
	core.Routes(app, g, &Category)
	core.Routes(app, e.Group("/v1/payment-methods"), &PaymentMethod)
	core.Routes(app, e.Group("/v1/payment-terms"), &PaymentTerm)
}

var PaymentMethod = core.Spec{
	Entity:     "PaymentMethod",
	Table:      "payment_method",
	Permission: "payment_methods",
	Fields: []core.Field{
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		core.F("kind", "kind", core.Text).With(core.NotNull,
			core.Pattern("cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other")),
		// Account where the money goes
		core.F("financialAccountId", "financial_account_id", core.UUID),
		// Fee of the card operator
		core.Dec("feePercent", "fee_percent", 4).With(core.DecimalMin("0", true), core.DecimalMax("100", true),
			core.DigitsRule(3, 4)).Value("0"),
		// D+N
		core.F("daysToSettle", "days_to_settle", core.Int).With(core.Min(0), core.MaxValue(365)).Value(0),
		core.F("maxInstallments", "max_installments", core.SmallInt).With(core.Min(1), core.MaxValue(48)).Value(1),
		// Store credit and bank slip: the sale leaves an open receivable
		core.F("generatesReceivable", "generates_receivable", core.Bool).Value(false),
		// Cash: the payment may be larger, with change
		core.F("allowsChange", "allows_change", core.Bool).Value(false),
		core.F("availableInPos", "available_in_pos", core.Bool).Value(true),
		core.F("sortOrder", "sort_order", core.Int).Value(0),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"name"},
	Hooks:  paymentMethodHooks{},
}

type paymentMethodHooks struct{ core.NoHooks }

func (paymentMethodHooks) Validate(tx *core.Tx, _ *core.Caller, record, _ *core.Record) error {
	account, ok := record.UUIDOf("financialAccountId")
	if !ok {
		return nil
	}
	var found bool
	if err := tx.Row("select exists (select 1 from financial_account where tenant_id = $1 and id = $2)", tx.Tenant, account).Scan(&found); err != nil {
		return core.DBErr(err)
	}
	if !found {
		return core.Invalid("financialAccountId", "Conta financeira não encontrada.")
	}
	return nil
}

var PaymentTerm = core.Spec{
	Entity:     "PaymentTerm",
	Table:      "payment_term",
	Permission: "payment_terms",
	Fields: []core.Field{
		// '30/60/90'
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		// [{days, percent}]: due days after the date, whose percents add to 100
		core.F("installments", "installments", core.JSONKind).With(core.NotEmpty, core.Max(48)).OrEmpty(),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"name"},
	Hooks:  paymentTermHooks{},
}

type paymentTermHooks struct{ core.NoHooks }

type termInstallment struct {
	days    *int64
	percent *decimal.Decimal
}

// installments are the installments as numbers, nil for what is missing or of another type
func installments(record *core.Record) []termInstallment {
	value, _ := record.Get("installments").(core.JSON)
	list, _ := value.V.([]any)
	out := []termInstallment{}
	for _, each := range list {
		item, _ := each.(map[string]any)
		var t termInstallment
		switch d := item["days"].(type) {
		case jsonNumber:
			if n, err := strconv.ParseInt(d.String(), 10, 64); err == nil {
				t.days = &n
			}
		case string:
			if n, err := strconv.ParseInt(strings.TrimSpace(d), 10, 64); err == nil {
				t.days = &n
			}
		}
		if raw, ok := item["percent"]; ok {
			if p, ok := core.ParseDecimal(raw); ok {
				t.percent = &p
			}
		}
		out = append(out, t)
	}
	return out
}

// The rules of each installment, as Bean Validation checks the items of the list
func (paymentTermHooks) Check(record *core.Record, errs *core.Errors) {
	for i, t := range installments(record) {
		var days, percent any
		if t.days != nil {
			days = *t.days
		}
		if t.percent != nil {
			percent = *t.percent
		}
		core.Check(errs, fmt.Sprintf("installments[%d].days", i), days,
			[]core.Rule{core.NotNull, core.Min(0), core.MaxValue(3650)})
		core.Check(errs, fmt.Sprintf("installments[%d].percent", i), percent,
			[]core.Rule{core.NotNull, core.DecimalMin("0", false), core.DecimalMax("100", true), core.DigitsRule(3, 4)})
	}
}

// lessOrEqual compares as Option<i64> does: none before any number
func lessOrEqual(a, b *int64) bool {
	switch {
	case a == nil:
		return true
	case b == nil:
		return false
	}
	return *a <= *b
}

// Percents add to exactly 100 and days go up (04 §8)
func (paymentTermHooks) Validate(_ *core.Tx, _ *core.Caller, record, _ *core.Record) error {
	list := installments(record)
	total := decimal.Zero
	for _, t := range list {
		if t.percent != nil {
			total = total.Add(*t.percent)
		}
	}
	if !total.Equal(decimal.NewFromInt(100)) {
		return core.Invalid("installments", fmt.Sprintf("A soma dos percentuais deve ser 100 (hoje %s).", core.Plain(total)))
	}
	for i := 1; i < len(list); i++ {
		if lessOrEqual(list[i].days, list[i-1].days) {
			return core.Invalid(fmt.Sprintf("installments[%d].days", i), "Os prazos devem ser crescentes.")
		}
	}
	stored := []any{}
	for _, t := range list {
		var days, percent any
		if t.days != nil {
			days = *t.days
		}
		if t.percent != nil {
			percent = core.Plain(*t.percent)
		}
		stored = append(stored, core.Obj("days", days, "percent", percent))
	}
	record.Set("installments", core.JSON{V: stored})
	return nil
}

// TreeNode is a record of a tree: its id, its parent and what is answered of it
type TreeNode struct {
	ID     uuid.UUID
	Parent *uuid.UUID
	Data   any
}

// Tree is the nodes as {data, children}, in their order; an unknown parent makes a root
func Tree(list []TreeNode) []any {
	nodes := make([]node, len(list))
	for i, n := range list {
		nodes[i] = node{id: n.ID, parent: n.Parent, data: n.Data}
	}
	return buildTree(nodes, nil)
}

// imageRoutes are PUT and DELETE /{id}/image of a register with one image in imagePath (02 §9.4)
func imageRoutes(app *core.App, g *core.Router, spec *core.Spec, folder string) {
	image := func(remove bool) fiber.Handler {
		return func(c fiber.Ctx) error {
			ctx := c.Context()
			caller, err := app.Authenticate(c)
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
			if err := caller.Require(spec.Action("update")); err != nil {
				return err
			}
			if err := core.ReplaceImage(ctx, app, caller, spec, "imagePath", folder, id, data); err != nil {
				return err
			}
			if remove {
				return core.NoContent(c)
			}
			view, err := core.Answer(ctx, app, caller, spec, id)
			if err != nil {
				return err
			}
			return core.OK(c, view)
		}
	}
	g.PUT("/:id/image", image(false))
	g.DELETE("/:id/image", image(true))
}
