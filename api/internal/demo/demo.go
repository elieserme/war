// Package demo is seed-demo (08 §4): a fictitious company with 90 days of operation, made
// through the endpoints of the API, so every rule applies (stock, average cost, numbering,
// cash, receivables and payables). Each operation runs at its moment of the past: after it,
// the dates of the rows it created (of the company) are moved back to that
// moment. It only adds a new company; it never touches another one, so it can run in
// production. The e-mails it causes (welcome, invitations) are held (core.Held, set by the
// command) and deleted from the outbox at the end, never sent.
package demo

import (
	"bytes"
	"context"
	crand "crypto/rand"
	"encoding/json"
	"fmt"
	"image"
	"image/color"
	"image/png"
	"io"
	"math"
	"math/rand/v2"
	"mime/multipart"
	"net/http"
	"net/textproto"
	"slices"
	"sort"
	"strconv"
	"strings"
	"time"
	"unicode"

	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

const days = 90

// The tables an operation writes, whose dates are moved back with it
var (
	saleTables     = []string{"sales_order", "sales_order_payment", "stock_movement", "financial_title", "financial_installment", "financial_transaction"}
	cashTables     = []string{"cash_session", "financial_transaction"}
	purchaseTables = []string{"purchase_order", "purchase_receipt", "stock_movement", "financial_title", "financial_installment", "financial_transaction"}
	serviceTables  = []string{"service_order", "service_order_payment", "service_order_status_history", "stock_movement", "financial_title", "financial_installment", "financial_transaction"}
)

// Options is the choices of a demonstration company
type Options struct {
	// The CNPJ of the company; a fictitious alphanumeric one (DEMO...) when not given
	CNPJ      string
	TradeName string
	// The password of every user; a random one, printed once, when not given
	Password string
	// The e-mail of the owner; dono.<cnpj>@<email domain> when not given
	OwnerEmail  string
	EmailDomain string
	// The seed of the random choices: the same seed makes the same company
	Seed   uint64
	Images bool
}

func Defaults() Options {
	return Options{TradeName: "Loja Demo", EmailDomain: "demo.decisao.net", Seed: 2026, Images: true}
}

func Parse(args []string) (Options, error) {
	o := Defaults()
	for i := 0; i < len(args); i++ {
		arg := args[i]
		value := func() (string, error) {
			if i+1 >= len(args) {
				return "", fmt.Errorf("%s needs a value", arg)
			}
			i++
			return args[i], nil
		}
		var err error
		switch arg {
		case "--cnpj":
			o.CNPJ, err = value()
		case "--trade-name":
			o.TradeName, err = value()
		case "--password":
			o.Password, err = value()
		case "--owner-email":
			o.OwnerEmail, err = value()
		case "--email-domain":
			o.EmailDomain, err = value()
		case "--seed":
			var text string
			if text, err = value(); err == nil {
				if o.Seed, err = strconv.ParseUint(text, 10, 64); err != nil {
					err = fmt.Errorf("--seed needs a number")
				}
			}
		case "--no-images":
			o.Images = false
		default:
			err = fmt.Errorf("Unknown option %s", arg)
		}
		if err != nil {
			return o, err
		}
	}
	return o, nil
}

type User struct {
	Role, Name, Email, UserID string
	token                     string
}

type Outcome struct {
	CompanyID, TradeName, Password string
	Users                          []User
	Counts                         map[string]int64
}

type item struct {
	id       string
	cost     decimal.Decimal
	category string
}

type product struct{ name, cost string }

// line is a category, the products (name, cost) of it and the color of its image
type line struct {
	category, color string
	items           []product
}

var lines = []line{
	{"Celulares", "#1e88e5", []product{{"Smartphone 128 GB", "899"}, {"Smartphone 256 GB", "1290"}, {"Smartphone 64 GB", "589"}, {"Smartphone Pro 256 GB", "2390"}}},
	{"Capas e películas", "#8e24aa", []product{{"Capa anti-impacto", "9.9"}, {"Capa de silicone", "6.5"}, {"Película de vidro 3D", "4.2"}, {"Película de privacidade", "8.9"}, {"Capa carteira", "14"}}},
	{"Carregadores e cabos", "#fb8c00", []product{{"Carregador USB-C 20 W", "24"}, {"Carregador turbo 33 W", "39"}, {"Cabo USB-C 1 m", "8.5"}, {"Cabo Lightning 1 m", "11"}, {"Carregador veicular", "17"}}},
	{"Fones de ouvido", "#43a047", []product{{"Fone Bluetooth TWS", "49"}, {"Fone com fio P2", "12"}, {"Headset gamer", "89"}, {"Fone esportivo", "35"}}},
	{"Informática", "#3949ab", []product{{"Notebook 15,6\" 8 GB", "2190"}, {"Notebook 14\" 16 GB", "3290"}, {"Monitor 24\" Full HD", "589"}, {"Mini PC", "1190"}}},
	{"Periféricos", "#00897b", []product{{"Mouse sem fio", "29"}, {"Teclado USB", "32"}, {"Kit teclado e mouse", "59"}, {"Webcam Full HD", "99"}, {"Mouse gamer", "69"}}},
	{"Armazenamento", "#6d4c41", []product{{"Pendrive 64 GB", "19"}, {"Cartão microSD 128 GB", "39"}, {"SSD 480 GB", "149"}, {"HD externo 1 TB", "259"}}},
	{"Redes", "#546e7a", []product{{"Roteador Wi-Fi 6", "219"}, {"Repetidor Wi-Fi", "79"}, {"Cabo de rede 5 m", "12"}, {"Switch 8 portas", "99"}}},
	{"Peças para celular", "#e53935", []product{{"Tela para smartphone", "120"}, {"Bateria para smartphone", "45"}, {"Conector de carga", "15"}, {"Alto-falante", "18"}}},
	{"Peças para notebook", "#d81b60", []product{{"Teclado para notebook", "95"}, {"Bateria para notebook", "160"}, {"Memória RAM 8 GB", "119"}, {"Cooler para notebook", "39"}}},
	{"Áudio e vídeo", "#fdd835", []product{{"Caixa de som Bluetooth", "89"}, {"Smart TV box", "159"}, {"Cabo HDMI 2 m", "14"}, {"Soundbar", "329"}}},
}

var brands = []string{"Nexa", "Volt", "Áurea", "Kyra", "Orbix", "Lumen"}

var services = [][3]string{
	{"Troca de tela de smartphone", "120", "UN"}, {"Troca de bateria de smartphone", "80", "UN"},
	{"Troca de conector de carga", "90", "UN"}, {"Formatação com backup", "150", "UN"},
	{"Limpeza interna de notebook", "130", "UN"}, {"Troca de teclado de notebook", "100", "UN"},
	{"Instalação de SSD e sistema", "120", "UN"}, {"Diagnóstico técnico", "60", "UN"},
	{"Remoção de vírus", "90", "UN"}, {"Configuração de rede Wi-Fi", "110", "UN"},
	{"Recuperação de dados", "350", "UN"}, {"Atualização de software", "50", "UN"},
	{"Troca de pasta térmica", "70", "UN"}, {"Reparo em placa", "250", "UN"},
	{"Instalação de programas", "60", "UN"}, {"Hora técnica em campo", "120", "HR"},
	{"Hora técnica remota", "90", "HR"}, {"Banho químico", "140", "UN"},
	{"Troca de alto-falante", "70", "UN"}, {"Montagem de computador", "180", "UN"},
}

var equipments = [][4]string{
	{"Celular", "Smartphone Kyra K5", "Tela trincada após queda", "Peças para celular"},
	{"Celular", "Smartphone Orbix X2", "Bateria descarrega rápido", "Peças para celular"},
	{"Celular", "Smartphone Nexa N10", "Não carrega", "Peças para celular"},
	{"Notebook", "Notebook Lumen L14", "Superaquecendo e desligando", "Peças para notebook"},
	{"Notebook", "Notebook Volt V15", "Teclado com teclas falhando", "Peças para notebook"},
	{"Notebook", "Notebook Áurea A3", "Muito lento", "Peças para notebook"},
	{"Tablet", "Tablet Nexa T8", "Não liga", "Peças para celular"},
}

type key struct{ warehouse, product string }

type column struct {
	name string
	date bool
}

type seed struct {
	ctx     context.Context
	http    *http.Client
	base    string
	db      *core.DB
	random  *rand.Rand
	options Options
	verbose bool
	columns map[string][]column
	counts  map[string]int64
	emails  []string
	today   time.Time
	tenant  string
	// ---- what the seed made
	password                                           string
	users                                              map[string]*User
	matriz, filial                                     string
	warehouseMatriz, warehouseReserve, warehouseFilial string
	products, services                                 []item
	customers, suppliers                               []string
	methods                                            map[string]string
	cashAccount, bankAccount, cardAccount              string
	stock                                              map[key]decimal.Decimal
}

// Run makes the company through the API at base, writing to the database only to move
// dates, read the invitation links and delete the held e-mails
func Run(ctx context.Context, base string, db *core.DB, options Options, verbose bool) (*Outcome, error) {
	s := &seed{ctx: ctx, http: &http.Client{Timeout: 2 * time.Minute}, base: strings.TrimRight(base, "/"), db: db,
		random: rand.New(rand.NewPCG(options.Seed, options.Seed^0x9E3779B97F4A7C15)), options: options,
		verbose: verbose, columns: map[string][]column{}, counts: map[string]int64{}, today: core.Today(),
		users: map[string]*User{}, methods: map[string]string{}, stock: map[key]decimal.Decimal{}}
	return s.run()
}

func (s *seed) run() (*Outcome, error) {
	s.password = s.options.Password
	if s.password == "" {
		s.password = randomPassword()
	}
	letter, digit := false, false
	for _, c := range s.password {
		letter = letter || unicode.IsLetter(c)
		digit = digit || (c >= '0' && c <= '9')
	}
	if len([]rune(s.password)) < 8 || !letter || !digit {
		return nil, fmt.Errorf("The password needs at least 8 characters, a letter and a number.")
	}
	var cnpj string
	if s.options.CNPJ != "" {
		cnpj = core.NormalizeCNPJ(s.options.CNPJ)
	} else {
		cnpj = CNPJ("DEMO" + s.randomText(4, "0123456789") + "0001")
	}
	if !core.IsValidCNPJ(cnpj) {
		given := s.options.CNPJ
		if given == "" {
			given = cnpj
		}
		return nil, fmt.Errorf("Invalid CNPJ: %s", given)
	}
	start := s.moment(-days-5, 9, 0)
	err := s.operateAll(cnpj, start)
	deleted := s.deleteMail()
	if err != nil {
		return nil, err
	}
	if deleted != nil {
		return nil, deleted
	}
	out := &Outcome{CompanyID: s.tenant, TradeName: s.options.TradeName, Password: s.password, Counts: s.counts}
	roles := make([]string, 0, len(s.users))
	for role := range s.users {
		roles = append(roles, role)
	}
	sort.Strings(roles)
	for _, role := range roles {
		out.Users = append(out.Users, *s.users[role])
	}
	return out, nil
}

func (s *seed) operateAll(cnpj string, start time.Time) error {
	since := s.mark()
	if err := s.setup(cnpj); err != nil {
		return err
	}
	if err := s.moved(since, start, nil); err != nil {
		return err
	}
	for _, step := range []func() error{s.operate, s.bills, s.settle, s.finish} {
		if err := step(); err != nil {
			return err
		}
	}
	return nil
}

type object = map[string]any

// ---- the company, its people and its registers
func (s *seed) setup(cnpj string) error {
	domain := s.options.EmailDomain
	slugOf := strings.ToLower(cnpj)
	ownerEmail := s.options.OwnerEmail
	if ownerEmail == "" {
		ownerEmail = fmt.Sprintf("dono.%s@%s", slugOf, domain)
	}
	ownerEmail = strings.ToLower(ownerEmail)
	s.emails = append(s.emails, ownerEmail)
	trade := s.options.TradeName
	body := object{
		"user": object{"name": "Helena Duarte", "email": ownerEmail, "password": s.password, "phone": "11987650000", "acceptTerms": true},
		"company": object{
			"cnpj": cnpj, "legalName": trade + " Comércio e Serviços LTDA", "tradeName": trade,
			"taxRegime": "simples_nacional", "phone": "1133330000",
			"address": object{"zipCode": "01310100", "street": "Avenida Paulista", "number": "1000", "district": "Bela Vista",
				"city": "São Paulo", "state": "SP"},
		},
	}
	status, text, err := s.request(http.MethodPost, "/v1/auth/signup", body, "")
	if err != nil {
		return err
	}
	if status == 409 {
		return fmt.Errorf("The company %s or the e-mail %s is already registered.", cnpj, ownerEmail)
	}
	signup, err := expect(http.MethodPost, "/v1/auth/signup", 201, status, text)
	if err != nil {
		return err
	}
	if s.tenant, err = str(signup, "company.id"); err != nil {
		return err
	}
	if err := s.loadColumns(); err != nil {
		return err
	}
	// The demo has more users and stores than the plan of the signup: the first plan without
	// limits, when there is one
	if _, err := s.db.Pool.Exec(s.ctx, `update public.subscription set plan_id = p.id from (select id from public.plan
		where active and max_users is null and max_stores is null and max_fiscal_documents is null order by sort_order, price limit 1) p
		where company_id = $1`, s.tenant); err != nil {
		return err
	}
	owner := &User{Role: "owner", Name: "Helena Duarte", Email: ownerEmail}
	if owner.UserID, err = str(signup, "user.id"); err != nil {
		return err
	}
	if owner.token, err = str(signup, "accessToken"); err != nil {
		return err
	}
	s.users["owner"] = owner
	s.log(fmt.Sprintf("Company %s (%s)", s.tenant, trade))

	found, err := s.get("/v1/roles?size=100")
	if err != nil {
		return err
	}
	roles := map[string]string{}
	for _, r := range list(found) {
		code, err := str(r, "code")
		if err != nil {
			return err
		}
		if roles[code], err = str(r, "id"); err != nil {
			return err
		}
	}
	for _, each := range [][2]string{{"admin", "Rafael Moreira"}, {"manager", "Patrícia Lima"}, {"seller", "Bruno Carvalho"},
		{"technician", "Diego Martins"}, {"stock_keeper", "Marcos Pereira"}, {"finance", "Juliana Rocha"}} {
		role, name := each[0], each[1]
		email := fmt.Sprintf("%s.%s@%s", strings.ReplaceAll(role, "_", "."), slugOf, domain)
		s.emails = append(s.emails, email)
		var roleID any
		if id, ok := roles[role]; ok {
			roleID = id
		}
		if _, err := s.post("/v1/users/invitations", object{"email": email, "name": name, "roleIds": []any{roleID}}); err != nil {
			return err
		}
		token, err := s.invitationToken(email)
		if err != nil {
			return err
		}
		accepted, err := s.send(http.MethodPost, "/v1/auth/invitations/"+token+"/accept",
			object{"name": name, "password": s.password}, "", 200)
		if err != nil {
			return err
		}
		user := &User{Role: role, Name: name, Email: email}
		if user.UserID, err = str(accepted, "user.id"); err != nil {
			return err
		}
		if user.token, err = str(accepted, "accessToken"); err != nil {
			return err
		}
		s.users[role] = user
	}
	s.count("users", int64(len(s.users)))

	// Stores and warehouses: the head office (from the signup) with a reserve, and a branch
	if s.matriz, err = s.getText("/v1/stores", "[0].id"); err != nil {
		return err
	}
	if s.warehouseMatriz, err = s.getText("/v1/warehouses?isDefault=true", "[0].id"); err != nil {
		return err
	}
	reserve, err := s.post("/v1/warehouses", object{"storeId": s.matriz, "code": "D02", "name": "Reserva"})
	if err != nil {
		return err
	}
	if s.warehouseReserve, err = str(reserve, "id"); err != nil {
		return err
	}
	branch, err := s.post("/v1/stores", object{"name": "Filial Centro", "cnpj": CNPJ(cnpj[:8] + "0002")})
	if err != nil {
		return err
	}
	if s.filial, err = str(branch, "id"); err != nil {
		return err
	}
	// A new store comes with its default warehouse
	if s.warehouseFilial, err = s.getText("/v1/warehouses?storeId="+s.filial+"&isDefault=true", "[0].id"); err != nil {
		return err
	}
	s.count("stores", 2)
	s.count("warehouses", 3)

	methods, err := s.get("/v1/payment-methods?size=100")
	if err != nil {
		return err
	}
	for _, each := range list(methods) {
		kind, _ := str(each, "kind")
		if _, ok := s.methods[kind]; !ok {
			s.methods[kind], _ = str(each, "id")
		}
	}
	accounts, err := s.get("/v1/financial-accounts?size=100")
	if err != nil {
		return err
	}
	for _, each := range list(accounts) {
		kind, _ := str(each, "kind")
		id, _ := str(each, "id")
		switch kind {
		case "cash":
			s.cashAccount = id
		case "checking":
			s.bankAccount = id
		case "card_receivables":
			s.cardAccount = id
		}
	}
	capital, err := s.financialCategory("1.03")
	if err != nil {
		return err
	}
	if _, err := s.post("/v1/financial-transactions", object{"accountId": s.bankAccount, "direction": "credit",
		"amount": "60000.00", "description": "Aporte inicial dos sócios", "categoryId": capital}); err != nil {
		return err
	}
	if err := s.partners(); err != nil {
		return err
	}
	if err := s.catalog(); err != nil {
		return err
	}
	return s.initialStock()
}

func (s *seed) partners() error {
	first := []string{"Ana", "Carlos", "Mariana", "João", "Fernanda", "Lucas", "Beatriz", "Pedro", "Camila", "Rafael",
		"Larissa", "Gustavo", "Aline", "Thiago", "Vanessa", "Rodrigo", "Priscila", "Felipe", "Tatiane", "André", "Renata",
		"Eduardo", "Simone", "Leandro"}
	last := []string{"Souza", "Oliveira", "Santos", "Almeida", "Ferreira", "Ribeiro", "Gomes", "Barbosa", "Araújo",
		"Cardoso", "Teixeira", "Mendes"}
	streets := []string{"Rua Augusta", "Rua da Consolação", "Rua Vergueiro", "Avenida Brigadeiro Luís Antônio",
		"Rua Teodoro Sampaio", "Rua Domingos de Morais", "Avenida Rebouças", "Rua Haddock Lobo"}
	const document = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ"
	for i := range 26 {
		name := fmt.Sprintf("%s %s %s", first[i%len(first)], pick(s, last), pick(s, last))
		body := object{
			"personType": "individual", "name": name, "isCustomer": true,
			"phone": "119" + s.randomText(8, "0123456789"), "email": slug(name) + "@example.com",
			"addresses": []any{object{"street": pick(s, streets), "number": strconv.Itoa(s.between(10, 3000)),
				"district": "Centro", "city": "São Paulo", "state": "SP",
				"zipCode": "01" + s.randomText(6, "0123456789"), "isDefault": true}},
		}
		id, err := s.postText("/v1/partners", body, "id")
		if err != nil {
			return err
		}
		s.customers = append(s.customers, id)
	}
	for _, name := range []string{"Clínica Bem Estar", "Escritório Contábil Prisma", "Escola Nova Geração", "Imobiliária Horizonte"} {
		body := object{"personType": "company", "name": name + " LTDA", "tradeName": name,
			"document": CNPJ("DM" + s.randomText(6, document) + "0001"), "isCustomer": true,
			"phone": "1131" + s.randomText(6, "0123456789"), "email": "contato@" + slug(name) + ".example.com"}
		id, err := s.postText("/v1/partners", body, "id")
		if err != nil {
			return err
		}
		s.customers = append(s.customers, id)
	}
	for _, name := range []string{"Distribuidora Conecta", "Atacado Mobile Center", "TecnoParts Importação",
		"Info Supply Distribuidora", "Acessórios Brasil Atacado", "Rede & Cabos Distribuidora", "Som e Imagem Atacadista",
		"Peças Express"} {
		body := object{"personType": "company", "name": name + " LTDA", "tradeName": name,
			"document": CNPJ("DM" + s.randomText(6, document) + "0001"), "isSupplier": true,
			"phone": "1140" + s.randomText(6, "0123456789"), "email": "vendas@" + slug(name) + ".example.com"}
		id, err := s.postText("/v1/partners", body, "id")
		if err != nil {
			return err
		}
		s.suppliers = append(s.suppliers, id)
	}
	s.count("customers", int64(len(s.customers)))
	s.count("suppliers", int64(len(s.suppliers)))
	return nil
}

func (s *seed) catalog() error {
	found, err := s.get("/v1/units?size=100")
	if err != nil {
		return err
	}
	units := map[string]string{}
	for _, u := range list(found) {
		code, _ := str(u, "code")
		units[code], _ = str(u, "id")
	}
	unit := func(code string) (string, error) {
		if id, ok := units[code]; ok {
			return id, nil
		}
		return "", fmt.Errorf("No unit %s", code)
	}
	var brandIDs []string
	for _, brand := range brands {
		id, err := s.postText("/v1/brands", object{"name": brand}, "id")
		if err != nil {
			return err
		}
		brandIDs = append(brandIDs, id)
	}
	sku := 0
	for n, l := range lines {
		categoryID, err := s.postText("/v1/product-categories", object{"name": l.category}, "id")
		if err != nil {
			return err
		}
		if err := s.categoryImage(categoryID, l.category, l.color); err != nil {
			return err
		}
		// Each product in two or three brands, until the category has its share of the 150
		share := 150 / len(lines)
		if n < 150%len(lines) {
			share++
		}
		in := func() int {
			count := 0
			for _, p := range s.products {
				if p.category == l.category {
					count++
				}
			}
			return count
		}
		for i := 0; in() < share; i++ {
			p := l.items[i%len(l.items)]
			cost := decimal.RequireFromString(p.cost)
			brand := (i/len(l.items) + n) % len(brands)
			price := round(cost.Mul(s.factor(1.6, 0.6)))
			unitCost := round(cost.Mul(s.factor(0.92, 0.16)))
			sku++
			minStock := "5"
			if cost.GreaterThan(decimal.NewFromInt(500)) {
				minStock = "2"
			}
			unitID, err := unit("UN")
			if err != nil {
				return err
			}
			body := object{"sku": fmt.Sprintf("P%04d", sku), "barcode": GTIN(fmt.Sprintf("200%09d", sku)),
				"name": p.name + " " + brands[brand], "categoryId": categoryID, "brandId": brandIDs[brand], "unitId": unitID,
				"salePrice": money(price), "costPrice": money(unitCost), "minStock": minStock}
			id, err := s.postText("/v1/products", body, "id")
			if err != nil {
				return err
			}
			s.products = append(s.products, item{id, unitCost, l.category})
			if len(s.products) == 150 {
				break
			}
		}
	}
	category := "Serviços técnicos"
	servicesCategory, err := s.postText("/v1/product-categories", object{"name": category}, "id")
	if err != nil {
		return err
	}
	if err := s.categoryImage(servicesCategory, category, "#757575"); err != nil {
		return err
	}
	for _, each := range services {
		unitID, err := unit(each[2])
		if err != nil {
			return err
		}
		body := object{"sku": fmt.Sprintf("S%03d", len(s.services)+1), "name": each[0], "kind": "service",
			"categoryId": servicesCategory, "unitId": unitID, "salePrice": money(decimal.RequireFromString(each[1]))}
		id, err := s.postText("/v1/products", body, "id")
		if err != nil {
			return err
		}
		s.services = append(s.services, item{id, decimal.Zero, category})
	}
	s.count("categories", int64(len(lines)+1))
	s.count("products", int64(len(s.products)))
	s.count("services", int64(len(s.services)))
	return nil
}

func (s *seed) categoryImage(id, name, color string) error {
	if !s.options.Images {
		return nil
	}
	data, err := categoryPNG(name, color)
	if err != nil {
		return err
	}
	var body bytes.Buffer
	form := multipart.NewWriter(&body)
	header := textproto.MIMEHeader{}
	header.Set("Content-Disposition", `form-data; name="file"; filename="categoria.png"`)
	header.Set("Content-Type", "image/png")
	part, err := form.CreatePart(header)
	if err != nil {
		return err
	}
	part.Write(data)
	form.Close()
	path := "/v1/product-categories/" + id + "/image"
	request, err := http.NewRequestWithContext(s.ctx, http.MethodPut, s.base+path, &body)
	if err != nil {
		return err
	}
	request.Header.Set("Authorization", "Bearer "+s.users["owner"].token)
	request.Header.Set("Accept", "application/json")
	request.Header.Set("Content-Type", form.FormDataContentType())
	response, err := s.http.Do(request)
	if err != nil {
		return fmt.Errorf("PUT %s: %w", path, err)
	}
	defer response.Body.Close()
	text, _ := io.ReadAll(response.Body)
	_, err = expect(http.MethodPut, path, 200, response.StatusCode, string(text))
	return err
}

func (s *seed) initialStock() error {
	var matriz, reserve, filial []any
	for _, p := range s.products {
		expensive := p.cost.GreaterThan(decimal.NewFromInt(500))
		quantity := s.between(20, 60)
		if expensive {
			quantity = s.between(4, 10)
		}
		matriz = append(matriz, s.line(s.warehouseMatriz, p, quantity))
		if s.between(0, 3) == 0 {
			quantity := s.between(10, 30)
			if expensive {
				quantity = s.between(2, 5)
			}
			reserve = append(reserve, s.line(s.warehouseReserve, p, quantity))
		}
		if s.between(0, 2) == 0 {
			quantity := s.between(8, 25)
			if expensive {
				quantity = s.between(2, 6)
			}
			filial = append(filial, s.line(s.warehouseFilial, p, quantity))
		}
	}
	for _, each := range []struct {
		warehouse string
		items     []any
	}{{s.warehouseMatriz, matriz}, {s.warehouseReserve, reserve}, {s.warehouseFilial, filial}} {
		body := object{"warehouseId": each.warehouse, "reason": "initial", "notes": "Saldo inicial da implantação", "items": each.items}
		if _, err := s.post("/v1/stock/adjustments", body); err != nil {
			return err
		}
	}
	s.count("initialStockLines", int64(len(matriz)+len(reserve)+len(filial)))
	return nil
}

func (s *seed) line(warehouse string, p item, quantity int) any {
	s.stock[key{warehouse, p.id}] = decimal.NewFromInt(int64(quantity))
	return object{"productId": p.id, "quantity": strconv.Itoa(quantity), "unitCost": money(p.cost)}
}

// ---- 90 days: purchases, sales at both stores and service orders, in their order
func (s *seed) operate() error {
	// The store opens Monday to Saturday
	var open []int
	for d := -days; d <= 0; d++ {
		if s.day(d).Weekday() != time.Sunday {
			open = append(open, d)
		}
	}
	purchaseDays := map[int]bool{}
	for i := range 15 {
		purchaseDays[open[i*len(open)/15]] = true
	}
	// 40 service orders, 5 of them in the last week: the board always has work in progress
	serviceDays := make([]int, 40)
	lastWeek := open[len(open)-6:]
	for i := range serviceDays {
		if i < 35 {
			serviceDays[i] = pick(s, open)
		} else {
			serviceDays[i] = pick(s, lastWeek)
		}
	}
	// 200 sales: busier on Saturdays and as the store gets known
	weights := make([]float64, len(open))
	sum := 0.0
	for i, d := range open {
		saturday := 1.0
		if s.day(d).Weekday() == time.Saturday {
			saturday = 1.6
		}
		weights[i] = saturday * (0.7 + 0.6*float64(d+days)/days) * (0.6 + 0.8*s.random.Float64())
		sum += weights[i]
	}
	sales := make([]int, len(open))
	type fraction struct {
		value float64
		index int
	}
	var fractions []fraction
	total := 0
	for i, w := range weights {
		share := 200 * w / sum
		sales[i] = int(share)
		total += sales[i]
		fractions = append(fractions, fraction{math.Mod(share, 1), i})
	}
	sort.SliceStable(fractions, func(i, j int) bool { return fractions[i].value > fractions[j].value })
	for _, f := range fractions[:200-total] {
		sales[f.index]++
	}
	for i, d := range open {
		if purchaseDays[d] {
			when := s.moment(d, 8, s.between(0, 50))
			since := s.mark()
			if err := s.purchase(); err != nil {
				return err
			}
			if err := s.moved(since, when, purchaseTables); err != nil {
				return err
			}
		}
		if sales[i] > 0 {
			if err := s.salesDay(d, sales[i]); err != nil {
				return err
			}
		}
		for _, sd := range serviceDays {
			if sd != d {
				continue
			}
			hour, minute := s.between(9, 18), s.between(0, 60)
			when := s.moment(d, hour, minute)
			since := s.mark()
			if err := s.serviceOrder(d); err != nil {
				return err
			}
			if err := s.moved(since, when, serviceTables); err != nil {
				return err
			}
		}
	}
	return nil
}

type operator struct{ user, store, warehouse string }

func (s *seed) salesDay(d, count int) error {
	// The seller at the head office, the manager at the branch, each with a cash session
	operators := []operator{{"seller", s.matriz, s.warehouseMatriz}, {"manager", s.filial, s.warehouseFilial}}
	sessions := map[string]string{}
	for _, o := range operators {
		when := s.moment(d, 8, 30)
		since := s.mark()
		body := object{"storeId": o.store, "financialAccountId": s.cashAccount, "openingAmount": "150.00"}
		session, err := s.send(http.MethodPost, "/v1/cash-sessions/open", body, o.user, 201)
		if err != nil {
			return err
		}
		if sessions[o.store], err = str(session, "id"); err != nil {
			return err
		}
		if err := s.moved(since, when, cashTables); err != nil {
			return err
		}
	}
	minutes := make([]int, count)
	for i := range minutes {
		minutes[i] = s.between(9*60, 19*60)
	}
	sort.Ints(minutes)
	for _, minute := range minutes {
		o := operators[1]
		if s.between(0, 3) < 2 {
			o = operators[0]
		}
		when := s.moment(d, minute/60, minute%60)
		since := s.mark()
		if err := s.sale(o.user, o.store, o.warehouse); err != nil {
			return err
		}
		if err := s.moved(since, when, saleTables); err != nil {
			return err
		}
	}
	for _, o := range operators {
		when := s.moment(d, 19, 10)
		since := s.mark()
		session := sessions[o.store]
		summary, err := s.send(http.MethodGet, "/v1/cash-sessions/"+session+"/summary", nil, o.user, 200)
		if err != nil {
			return err
		}
		expected, err := str(summary, "expected")
		if err != nil {
			return err
		}
		if _, err := s.send(http.MethodPost, "/v1/cash-sessions/"+session+"/close",
			object{"closingAmountDeclared": expected}, o.user, 200); err != nil {
			return err
		}
		if err := s.moved(since, when, cashTables); err != nil {
			return err
		}
	}
	s.count("cashSessions", 2)
	return nil
}

func (s *seed) sale(seller, store, warehouse string) error {
	var available []item
	for _, p := range s.products {
		if !s.available(warehouse, p.id).LessThan(decimal.NewFromInt(1)) {
			available = append(available, p)
		}
	}
	howMany := s.between(1, 4)
	var items []any
	type soldLine struct {
		product  string
		quantity decimal.Decimal
	}
	var sold []soldLine
	for _, p := range distinct(s, available, howMany) {
		quantity := 1
		if !p.cost.GreaterThan(decimal.NewFromInt(300)) {
			most := int(s.available(warehouse, p.id).IntPart())
			quantity = min(s.between(1, 4), most)
		}
		line := object{"productId": p.id, "quantity": strconv.Itoa(quantity)}
		if s.between(0, 8) == 0 {
			line["discountPercent"] = "5"
		}
		items = append(items, line)
		sold = append(sold, soldLine{p.id, decimal.NewFromInt(int64(quantity))})
	}
	if len(items) == 0 {
		return nil
	}
	var customer any
	if s.between(0, 10) < 4 {
		customer = pick(s, s.customers)
	}
	channel := "counter"
	if s.between(0, 10) >= 7 {
		channel = pick(s, []string{"phone", "online", "mobile"})
	}
	body := object{"storeId": store, "customerId": customer, "channel": channel, "items": items}
	// A few quotes that were never closed (older ones expire), the rest sold at once
	if s.between(0, 14) == 0 {
		quote, err := s.send(http.MethodPost, "/v1/sales-orders", body, seller, 201)
		if err != nil {
			return err
		}
		id, err := str(quote, "id")
		if err != nil {
			return err
		}
		if _, err := s.send(http.MethodPost, "/v1/sales-orders/"+id+"/quote", nil, seller, 200); err != nil {
			return err
		}
		s.count("salesOrders", 1)
		s.count("quotes", 1)
		return nil
	}
	calculated, err := s.send(http.MethodPost, "/v1/sales-orders/calculate", body, seller, 200)
	if err != nil {
		return err
	}
	text, err := str(calculated, "total")
	if err != nil {
		return err
	}
	total := decimal.RequireFromString(text)
	roll := s.between(0, 100)
	method := func(kind string) string { return s.methods[kind] }
	var payment object
	switch {
	case roll < 30:
		received := total.Div(decimal.NewFromInt(10)).Ceil().Mul(decimal.NewFromInt(10))
		payment = object{"paymentMethodId": method("cash"), "amount": money(total), "receivedAmount": money(received)}
	case roll < 60:
		payment = object{"paymentMethodId": method("pix"), "amount": money(total)}
	case roll < 75:
		payment = object{"paymentMethodId": method("debit_card"), "amount": money(total)}
	case roll < 93:
		installments := 1
		if total.GreaterThan(decimal.NewFromInt(300)) {
			installments = s.between(1, 7)
		}
		payment = object{"paymentMethodId": method("credit_card"), "amount": money(total), "installments": installments}
	case customer == nil:
		payment = object{"paymentMethodId": method("credit_card"), "amount": money(total), "installments": 1}
	default:
		payment = object{"paymentMethodId": method("store_credit"), "amount": money(total), "installments": s.between(2, 5)}
	}
	body["complete"] = true
	body["payments"] = []any{payment}
	sale, err := s.send(http.MethodPost, "/v1/sales-orders", body, seller, 201)
	if err != nil {
		return err
	}
	s.count("salesOrders", 1)
	for _, l := range sold {
		k := key{warehouse, l.product}
		s.stock[k] = s.stock[k].Sub(l.quantity)
	}
	// Now and then a return on the same day (not of store credit, whose title would be paid later)
	if s.between(0, 40) == 0 && roll < 93 {
		id, err := str(sale, "id")
		if err != nil {
			return err
		}
		if _, err := s.send(http.MethodPost, "/v1/sales-orders/"+id+"/cancel",
			object{"reason": "Devolução do cliente"}, "manager", 200); err != nil {
			return err
		}
		for _, l := range sold {
			k := key{warehouse, l.product}
			s.stock[k] = s.stock[k].Add(l.quantity)
		}
		s.count("cancelledSales", 1)
	}
	return nil
}

func (s *seed) purchase() error {
	// What is lowest at the head office, from one supplier
	warehouse := s.warehouseMatriz
	low := slices.Clone(s.products)
	per := func(p item) decimal.Decimal {
		n := int64(5)
		if p.cost.GreaterThan(decimal.NewFromInt(500)) {
			n = 1
		}
		return s.available(warehouse, p.id).Div(decimal.NewFromInt(n))
	}
	sort.SliceStable(low, func(i, j int) bool { return per(low[i]).LessThan(per(low[j])) })
	take := s.between(6, 12)
	var items []any
	type bought struct {
		product  string
		quantity decimal.Decimal
	}
	var lines []bought
	for _, p := range low[:min(take, len(low))] {
		quantity := s.between(15, 40)
		if p.cost.GreaterThan(decimal.NewFromInt(500)) {
			quantity = s.between(3, 6)
		}
		unitCost := round(p.cost.Mul(s.factor(0.95, 0.1)))
		items = append(items, object{"productId": p.id, "quantity": strconv.Itoa(quantity), "unitCost": money(unitCost)})
		lines = append(lines, bought{p.id, decimal.NewFromInt(int64(quantity))})
	}
	supplier := pick(s, s.suppliers)
	freight := decimal.NewFromInt(int64(s.between(0, 4) * 25))
	order, err := s.postText("/v1/purchase-orders", object{"supplierId": supplier, "storeId": s.matriz,
		"freightAmount": money(freight), "items": items}, "id")
	if err != nil {
		return err
	}
	if _, err := s.send(http.MethodPost, "/v1/purchase-orders/"+order+"/send", nil, "owner", 200); err != nil {
		return err
	}
	receipt, err := s.send(http.MethodPost, "/v1/purchase-orders/"+order+"/receive", nil, "owner", 201)
	if err != nil {
		return err
	}
	id, err := str(receipt, "id")
	if err != nil {
		return err
	}
	invoice := object{"invoiceNumber": strconv.Itoa(s.between(1000, 99999)), "invoiceDate": core.FormatDate(s.today)}
	if _, err := s.send(http.MethodPost, "/v1/purchase-receipts/"+id+"/confirm", invoice, "owner", 200); err != nil {
		return err
	}
	for _, l := range lines {
		k := key{warehouse, l.product}
		s.stock[k] = s.stock[k].Add(l.quantity)
	}
	s.count("purchaseOrders", 1)
	return nil
}

func (s *seed) serviceOrder(d int) error {
	equipment := pick(s, equipments)
	kind, model, issue, partCategory := equipment[0], equipment[1], equipment[2], equipment[3]
	var candidates []item
	for _, p := range s.products {
		if p.category == partCategory && !s.available(s.warehouseMatriz, p.id).LessThan(decimal.NewFromInt(1)) {
			candidates = append(candidates, p)
		}
	}
	var part *item
	if chosen := distinct(s, candidates, 1); len(chosen) > 0 {
		part = &chosen[0]
	}
	labor := s.services[s.between(0, 15)]
	items := []any{object{"productId": labor.id, "quantity": "1"}}
	withPart := false
	if part != nil && s.between(0, 4) > 0 {
		items = append(items, object{"productId": part.id, "quantity": "1"})
		withPart = true
	}
	body := object{
		"customerId": pick(s, s.customers), "storeId": s.matriz, "technicianId": s.users["technician"].UserID,
		"priority": pick(s, []string{"normal", "normal", "normal", "high", "low", "urgent"}), "reportedIssue": issue,
		"equipments": []any{object{"equipmentType": kind, "model": model,
			"serialNumber": "SN" + s.randomText(8, "0123456789ABCDEF")}},
		"items": items,
	}
	order, err := s.post("/v1/service-orders", body)
	if err != nil {
		return err
	}
	id, err := str(order, "id")
	if err != nil {
		return err
	}
	// How far it went depends on its age: the old ones were delivered
	age := -d
	var target string
	switch {
	case age > 20:
		switch s.between(0, 10) {
		case 0:
			target = "cancelled"
		case 1:
			target = "completed"
		default:
			target = "delivered"
		}
	case age > 7:
		target = pick(s, []string{"delivered", "delivered", "completed", "in_progress", "awaiting_parts"})
	default:
		target = pick(s, []string{"open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed"})
	}
	path := "/v1/service-orders/" + id
	status := func(to string) error {
		_, err := s.postOK(path+"/status", object{"status": to})
		return err
	}
	switch {
	case target == "cancelled":
		if _, err := s.postOK(path+"/cancel", object{"reason": "Cliente desistiu do reparo"}); err != nil {
			return err
		}
	case target != "open":
		if err := status("diagnosing"); err != nil {
			return err
		}
		if target == "diagnosing" {
			break
		}
		if err := status("awaiting_approval"); err != nil {
			return err
		}
		if target == "awaiting_approval" {
			break
		}
		contact, err := str(order, "contactName")
		if err != nil {
			return err
		}
		channel := pick(s, []string{"whatsapp", "telefone", "presencial"})
		if _, err := s.postOK(path+"/approval", object{"approved": true, "approvedByName": contact, "channel": channel}); err != nil {
			return err
		}
		if target == "approved" {
			break
		}
		if err := status("in_progress"); err != nil {
			return err
		}
		if target == "awaiting_parts" {
			if err := status("awaiting_parts"); err != nil {
				return err
			}
			break
		}
		if target != "completed" && target != "delivered" {
			break
		}
		finished, err := s.postOK(path+"/complete", object{"diagnosis": "Defeito confirmado na avaliação",
			"solution": "Reparo realizado e testado", "warrantyDays": 90})
		if err != nil {
			return err
		}
		if part != nil && withPart {
			k := key{s.warehouseMatriz, part.id}
			s.stock[k] = s.stock[k].Sub(decimal.NewFromInt(1))
		}
		if target == "delivered" {
			total, err := str(finished, "total")
			if err != nil {
				return err
			}
			method := s.methods[pick(s, []string{"pix", "pix", "debit_card", "credit_card"})]
			if _, err := s.postOK(path+"/deliver", object{"payments": []any{object{"paymentMethodId": method, "amount": total}}}); err != nil {
				return err
			}
		}
	}
	s.count("serviceOrders", 1)
	s.count("serviceOrders."+target, 1)
	return nil
}

// ---- the monthly bills, paid on their due dates except the last energy bill
func (s *seed) bills() error {
	type bill struct {
		code, description, amount string
		dueDay                    int
	}
	list := []bill{{"2.05", "Aluguel da loja", "4800", 10}, {"2.06", "Energia elétrica", "0", 15},
		{"2.08", "Internet e telefone", "249.90", 20}, {"2.03", "Folha de pagamento", "14200", 5},
		{"2.09", "Impostos (DAS)", "0", 20}}
	categories := map[string]string{}
	thisMonth := s.today.AddDate(0, 0, 1-s.today.Day())
	for back := 3; back >= 0; back-- {
		first := thisMonth.AddDate(0, -back, 0)
		for _, b := range list {
			if _, ok := categories[b.code]; !ok {
				id, err := s.financialCategory(b.code)
				if err != nil {
					return err
				}
				categories[b.code] = id
			}
			amount := decimal.RequireFromString(b.amount)
			value := amount
			if !amount.IsPositive() {
				if b.code == "2.06" {
					value = round(decimal.NewFromInt(int64(650 + s.between(0, 300))))
				} else {
					value = round(decimal.NewFromInt(int64(1400 + s.between(0, 900))))
				}
			}
			due := first.AddDate(0, 0, b.dueDay-1)
			title, err := s.post("/v1/financial-titles", object{
				"kind": "payable", "description": b.description + " " + first.Format("01/2006"),
				"categoryId": categories[b.code], "issueDate": core.FormatDate(first), "competenceDate": core.FormatDate(first),
				"totalAmount":  money(value),
				"installments": []any{object{"dueDate": core.FormatDate(due), "amount": money(value)}},
			})
			if err != nil {
				return err
			}
			lastEnergy := b.code == "2.06" && due.Before(s.today) && !due.Before(s.today.AddDate(0, 0, -30))
			if due.Before(s.today) && !lastEnergy {
				installment, err := str(title, "installments[0].id")
				if err != nil {
					return err
				}
				if _, err := s.postOK("/v1/financial-installments/"+installment+"/settle",
					object{"accountId": s.bankAccount, "paidAt": core.FormatDate(due)}); err != nil {
					return err
				}
			}
			s.count("bills", 1)
		}
	}
	return nil
}

// ---- what fell due: card receivables arrive, most store credit and supplier bills are paid
func (s *seed) settle() error {
	overdue, err := s.get("/v1/financial-installments?overdue=true&size=10000")
	if err != nil {
		return err
	}
	storeCredit, hasStoreCredit := s.methods["store_credit"]
	var cards []string
	for _, kind := range []string{"credit_card", "debit_card"} {
		if id, ok := s.methods[kind]; ok {
			cards = append(cards, id)
		}
	}
	for _, each := range list(overdue) {
		source, err := str(each, "sourceType")
		if err != nil {
			return err
		}
		method, hasMethod := each.(map[string]any)["paymentMethodId"].(string)
		var pay bool
		switch {
		case source == "purchase_receipt":
			pay = s.between(0, 10) < 9
		case (source == "sales_order" || source == "service_order") && hasMethod && hasStoreCredit && method == storeCredit:
			pay = s.between(0, 10) < 7
		case source == "sales_order" || source == "service_order":
			pay = true
		}
		account := s.bankAccount
		if hasMethod && slices.Contains(cards, method) && s.cardAccount != "" {
			account = s.cardAccount
		}
		if pay {
			id, err := str(each, "id")
			if err != nil {
				return err
			}
			due, err := str(each, "dueDate")
			if err != nil {
				return err
			}
			if _, err := s.postOK("/v1/financial-installments/"+id+"/settle", object{"accountId": account, "paidAt": due}); err != nil {
				return err
			}
			s.count("settledInstallments", 1)
		}
	}
	return nil
}

func (s *seed) finish() error {
	// The last movement of each balance, now in the past (as the owner: core.DB.Acquire)
	conn, err := s.db.Acquire(s.ctx)
	if err != nil {
		return err
	}
	defer conn.Release()
	_, err = conn.Exec(s.ctx, `update stock_balance b set last_movement_at = m.at
		from (select product_id, warehouse_id, max(occurred_at) as at from stock_movement where tenant_id = $1 group by 1, 2) m
		where b.tenant_id = $1 and b.product_id = m.product_id and b.warehouse_id = m.warehouse_id`, s.tenant)
	return err
}

// deleteMail: the welcome and invitation e-mails of the demo users are never sent: held,
// and then deleted (also one a worker without the hold sent, so none of the demo stays)
func (s *seed) deleteMail() error {
	if len(s.emails) == 0 {
		return nil
	}
	_, err := s.db.Pool.Exec(s.ctx, "delete from public.email_outbox where to_email = any($1)", s.emails)
	return err
}

// ---- moving an operation to its moment
func (s *seed) loadColumns() error {
	rows, err := s.db.Pool.Query(s.ctx, `select c.table_name::text, c.column_name::text, c.data_type = 'date'
		from information_schema.columns c
		where c.table_schema = 'public' and c.data_type in ('date', 'timestamp with time zone')
			and exists (select 1 from information_schema.columns t where t.table_schema = 'public' and t.table_name = c.table_name and t.column_name = 'created_at')
			and exists (select 1 from information_schema.columns t where t.table_schema = 'public' and t.table_name = c.table_name and t.column_name = 'tenant_id')
			and c.table_name not like 'audit%'
		order by 1, 2`)
	if err != nil {
		return err
	}
	defer rows.Close()
	for rows.Next() {
		var table, name string
		var date bool
		if err := rows.Scan(&table, &name, &date); err != nil {
			return err
		}
		s.columns[table] = append(s.columns[table], column{name, date})
	}
	return rows.Err()
}

// mark is the instant before an operation: the rows created from it on are the operation's
func (s *seed) mark() time.Time { return core.Now().Add(-time.Millisecond) }

var saoPaulo = time.FixedZone("BRT", -3*3600)

// moved moves the dates of the rows created since (of these tables, or all) to when
func (s *seed) moved(since, when time.Time, tables []string) error {
	shift := core.Now().Sub(when)
	if shift < time.Minute {
		return nil
	}
	y, m, d := when.In(saoPaulo).Date()
	days := int(s.today.Sub(time.Date(y, m, d, 0, 0, 0, 0, time.UTC)).Hours() / 24)
	micros := shift.Microseconds()
	if tables == nil {
		for table := range s.columns {
			tables = append(tables, table)
		}
		sort.Strings(tables)
	}
	// The company tables as the owner (core.DB.Acquire), whatever the session of the connection
	conn, err := s.db.Acquire(s.ctx)
	if err != nil {
		return err
	}
	defer conn.Release()
	tx, err := conn.Begin(s.ctx)
	if err != nil {
		return err
	}
	defer tx.Rollback(context.WithoutCancel(s.ctx))
	for _, table := range tables {
		columns, ok := s.columns[table]
		if !ok {
			continue
		}
		var set []string
		dated := false
		for _, c := range columns {
			if c.date {
				set = append(set, fmt.Sprintf("%s = %s - $4::int", c.name, c.name))
				dated = true
			} else {
				set = append(set, fmt.Sprintf("%s = %s - $2 * interval '1 microsecond'", c.name, c.name))
			}
		}
		sql := fmt.Sprintf("update %s set %s where tenant_id = $3 and created_at >= $1", table, strings.Join(set, ", "))
		args := []any{since, micros, s.tenant}
		if dated {
			args = append(args, days)
		}
		if _, err := tx.Exec(s.ctx, sql, args...); err != nil {
			return fmt.Errorf("Moving %s: %w", table, err)
		}
	}
	return tx.Commit(s.ctx)
}

func (s *seed) day(d int) time.Time { return s.today.AddDate(0, 0, d) }

// moment is a moment of a day of the past (0 = today), in the time zone of the company
func (s *seed) moment(d, hour, minute int) time.Time {
	second := s.between(0, 60)
	day := s.day(d)
	return time.Date(day.Year(), day.Month(), day.Day(), hour, minute, second, 0, time.UTC).Add(3 * time.Hour)
}

// ---- HTTP
func (s *seed) get(path string) (any, error) { return s.send(http.MethodGet, path, nil, "owner", 200) }

func (s *seed) getText(path, at string) (string, error) {
	found, err := s.get(path)
	if err != nil {
		return "", err
	}
	return str(found, at)
}

func (s *seed) post(path string, body any) (any, error) {
	return s.send(http.MethodPost, path, body, "owner", 201)
}

func (s *seed) postText(path string, body any, at string) (string, error) {
	created, err := s.post(path, body)
	if err != nil {
		return "", err
	}
	return str(created, at)
}

func (s *seed) postOK(path string, body any) (any, error) {
	return s.send(http.MethodPost, path, body, "owner", 200)
}

func (s *seed) request(method, path string, body any, user string) (int, string, error) {
	var reader io.Reader
	if body != nil {
		data, err := json.Marshal(body)
		if err != nil {
			return 0, "", err
		}
		reader = bytes.NewReader(data)
	}
	request, err := http.NewRequestWithContext(s.ctx, method, s.base+path, reader)
	if err != nil {
		return 0, "", err
	}
	request.Header.Set("Accept", "application/json")
	if u, ok := s.users[user]; ok && user != "" {
		request.Header.Set("Authorization", "Bearer "+u.token)
	}
	if body != nil {
		request.Header.Set("Content-Type", "application/json")
	}
	response, err := s.http.Do(request)
	if err != nil {
		return 0, "", fmt.Errorf("%s %s: %w", method, path, err)
	}
	defer response.Body.Close()
	text, _ := io.ReadAll(response.Body)
	return response.StatusCode, string(text), nil
}

func (s *seed) send(method, path string, body any, user string, expected int) (any, error) {
	status, text, err := s.request(method, path, body, user)
	if err != nil {
		return nil, err
	}
	// The access token lasts 15 minutes: sign in again once
	if current, ok := s.users[user]; status == 401 && ok {
		code, signedText, err := s.request(http.MethodPost, "/v1/auth/signin",
			object{"email": current.Email, "password": s.password}, "")
		if err != nil {
			return nil, err
		}
		signed, err := expect(http.MethodPost, "/v1/auth/signin", 200, code, signedText)
		if err != nil {
			return nil, err
		}
		if current.token, err = str(signed, "accessToken"); err != nil {
			return nil, err
		}
		if status, text, err = s.request(method, path, body, user); err != nil {
			return nil, err
		}
	}
	return expect(method, path, expected, status, text)
}

func (s *seed) invitationToken(email string) (string, error) {
	var link *string
	err := s.db.Pool.QueryRow(s.ctx, `select payload ->> 'link' from public.email_outbox where to_email = $1
		and template = 'invite' order by created_at desc limit 1`, email).Scan(&link)
	if err != nil || link == nil {
		return "", fmt.Errorf("No invitation e-mail to %s", email)
	}
	_, token, found := strings.Cut(*link, "token=")
	if !found {
		return "", fmt.Errorf("No token in the invitation to %s", email)
	}
	return token, nil
}

func (s *seed) financialCategory(code string) (string, error) {
	return s.getText("/v1/financial-categories?code="+code, "[0].id")
}

// ---- values
func (s *seed) available(warehouse, product string) decimal.Decimal {
	return s.stock[key{warehouse, product}]
}

func (s *seed) count(name string, value int64) { s.counts[name] += value }

// between is a random integer in [low, high)
func (s *seed) between(low, high int) int { return low + s.random.IntN(high-low) }

func pick[T any](s *seed, list []T) T { return list[s.random.IntN(len(list))] }

// distinct is count of the list, in a random order
func distinct[T any](s *seed, list []T, count int) []T {
	type keyed struct {
		key  uint32
		item T
	}
	all := make([]keyed, len(list))
	for i, each := range list {
		all[i] = keyed{s.random.Uint32(), each}
	}
	sort.SliceStable(all, func(i, j int) bool { return all[i].key < all[j].key })
	out := make([]T, 0, count)
	for _, k := range all[:min(count, len(all))] {
		out = append(out, k.item)
	}
	return out
}

// factor is base + a random part of spread
func (s *seed) factor(base, spread float64) decimal.Decimal {
	return decimal.NewFromFloat(base + s.random.Float64()*spread)
}

func (s *seed) randomText(length int, alphabet string) string {
	letters := []rune(alphabet)
	out := make([]rune, length)
	for i := range out {
		out[i] = letters[s.random.IntN(len(letters))]
	}
	return string(out)
}

func (s *seed) log(line string) {
	if s.verbose {
		fmt.Println(line)
	}
}

func expect(method, path string, expected, status int, text string) (any, error) {
	if status != expected {
		return nil, fmt.Errorf("%s %s: expected %d, got %d %s", method, path, expected, status, text)
	}
	if text == "" {
		return map[string]any{}, nil
	}
	var v any
	decoder := json.NewDecoder(strings.NewReader(text))
	decoder.UseNumber()
	if err := decoder.Decode(&v); err != nil {
		return nil, fmt.Errorf("%s %s: %w", method, path, err)
	}
	return v, nil
}

// str is the text at the path (a.b[0].c); fails when missing
func str(node any, path string) (string, error) {
	for _, part := range strings.Split(path, ".") {
		name, index := part, -1
		if open := strings.Index(part, "["); open >= 0 && strings.HasSuffix(part, "]") {
			name = part[:open]
			if n, err := strconv.Atoi(part[open+1 : len(part)-1]); err == nil {
				index = n
			}
		}
		if name != "" {
			m, _ := node.(map[string]any)
			node = m[name]
		}
		if index >= 0 {
			l, _ := node.([]any)
			if index < len(l) {
				node = l[index]
			} else {
				node = nil
			}
		}
	}
	switch v := node.(type) {
	case string:
		return v, nil
	case json.Number:
		return v.String(), nil
	case bool:
		return strconv.FormatBool(v), nil
	}
	return "", fmt.Errorf("No %s", path)
}

func list(node any) []any { l, _ := node.([]any); return l }

// randomPassword is not from the seeded random: the same --seed must not give the same
// password
func randomPassword() string {
	const alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789"
	data := make([]byte, 14)
	crand.Read(data)
	for i, b := range data {
		data[i] = alphabet[int(b)%len(alphabet)]
	}
	return "Demo-" + string(data) + "7"
}

// round is two decimals; above 50, the price ends in ,90
func round(value decimal.Decimal) decimal.Decimal {
	value = value.Round(2)
	if value.GreaterThan(decimal.NewFromInt(50)) {
		return value.Floor().Add(decimal.New(90, -2))
	}
	return value
}

func money(value decimal.Decimal) string { return value.Round(2).StringFixed(2) }

func slug(text string) string {
	replacer := strings.NewReplacer("á", "a", "à", "a", "â", "a", "ã", "a", "ä", "a", "Á", "a", "À", "a", "Â", "a", "Ã", "a",
		"é", "e", "ê", "e", "É", "e", "Ê", "e", "í", "i", "Í", "i", "ó", "o", "ô", "o", "õ", "o", "Ó", "o", "Ô", "o", "Õ", "o",
		"ú", "u", "ü", "u", "Ú", "u", "ç", "c", "Ç", "c")
	var plain strings.Builder
	for _, c := range replacer.Replace(text) {
		if c < 128 && (unicode.IsLetter(c) || unicode.IsDigit(c) || c == ' ') {
			plain.WriteRune(c)
		}
	}
	return strings.Join(strings.Fields(strings.ToLower(plain.String())), ".")
}

// CNPJ is the check digits of a CNPJ base of 12 characters (alphanumeric: each one is worth
// its ASCII code − 48)
func CNPJ(base12 string) string {
	value := strings.ToUpper(base12)
	for range 2 {
		weight, total := len(value)-7, 0
		for _, c := range []byte(value) {
			total += (int(c) - 48) * weight
			if weight == 2 {
				weight = 9
			} else {
				weight--
			}
		}
		if rest := total % 11; rest < 2 {
			value += "0"
		} else {
			value += strconv.Itoa(11 - rest)
		}
	}
	return value
}

// GTIN is a GTIN-13 of restricted circulation (prefix 2): never a real product's
func GTIN(first12 string) string {
	sum := 0
	for i, c := range []byte(first12) {
		weight := 1
		if i%2 == 1 {
			weight = 3
		}
		sum += int(c-'0') * weight
	}
	return first12 + strconv.Itoa((10-sum%10)%10)
}

// glyph is the letters of the category initials, 5×7
func glyph(letter rune) [7]byte {
	switch letter {
	case 'A', 'Á':
		return [7]byte{0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11}
	case 'C':
		return [7]byte{0x0F, 0x10, 0x10, 0x10, 0x10, 0x10, 0x0F}
	case 'F':
		return [7]byte{0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10}
	case 'I':
		return [7]byte{0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E}
	case 'O':
		return [7]byte{0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E}
	case 'P':
		return [7]byte{0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10}
	case 'R':
		return [7]byte{0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11}
	case 'S':
		return [7]byte{0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E}
	case 'T':
		return [7]byte{0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04}
	case 'V':
		return [7]byte{0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04}
	}
	return [7]byte{0x1F, 0x1F, 0x1F, 0x1F, 0x1F, 0x1F, 0x1F}
}

// categoryPNG is a square of the color with the white initials of the name (of its words
// of 3 letters or more), as PNG
func categoryPNG(name, hex string) ([]byte, error) {
	const size, dot = 480, 24
	channel := func(at int) uint8 {
		v, _ := strconv.ParseUint(hex[at:at+2], 16, 8)
		return uint8(v)
	}
	img := image.NewRGBA(image.Rect(0, 0, size, size))
	background := color.RGBA{channel(1), channel(3), channel(5), 255}
	for y := range size {
		for x := range size {
			img.Set(x, y, background)
		}
	}
	var initials []rune
	for _, word := range strings.Split(name, " ") {
		if len([]rune(word)) > 2 && len(initials) < 2 {
			initials = append(initials, unicode.ToUpper([]rune(word)[0]))
		}
	}
	width := len(initials)*6*dot - dot
	left, top := (size-width)/2, (size-7*dot)/2
	white := color.RGBA{255, 255, 255, 255}
	for n, letter := range initials {
		for row, bits := range glyph(letter) {
			for col := range 5 {
				if bits&(0x10>>col) == 0 {
					continue
				}
				x, y := left+(n*6+col)*dot, top+row*dot
				for dy := range dot {
					for dx := range dot {
						img.Set(x+dx, y+dy, white)
					}
				}
			}
		}
	}
	var out bytes.Buffer
	if err := png.Encode(&out, img); err != nil {
		return nil, err
	}
	return out.Bytes(), nil
}
