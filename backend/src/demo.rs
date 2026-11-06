//! seed-demo (08 §4): a fictitious company with 90 days of operation, made through the
//! endpoints of the API, so every rule applies (stock, average cost, numbering, cash,
//! receivables and payables). Each operation runs at its moment of the past: after it, the
//! dates of the rows it created are moved back to that moment. It only adds a new company;
//! it never touches another one, so it can run in production. The e-mails it causes
//! (welcome, invitations) are held (mail::HELD, set by the command) and deleted from the
//! outbox at the end, never sent.

use crate::core::db::Db;
use crate::entities::company::{self as tables, stock_balance, stock_movement};
use crate::entities::global::email_outbox;
use sea_orm::sea_query::{Expr, ExprTrait, Func, Query};
use sea_orm::{
    ColumnTrait, ColumnType, DatabaseTransaction, DbErr, EntityTrait, Iterable, QueryFilter,
    QueryOrder,
};
use std::collections::{BTreeMap, HashMap, HashSet};
use std::net::SocketAddr;
use std::str::FromStr;
use std::sync::atomic::Ordering;

use chrono::{DateTime, Datelike, Days, Months, NaiveDate, Utc, Weekday};
use rand::rngs::StdRng;
use rand::{RngExt, SeedableRng};
use reqwest::Method;
use rust_decimal::prelude::FromPrimitive;
use rust_decimal::{Decimal, RoundingStrategy};
use serde_json::{Value, json};

use crate::core::{documents, ids, mail, settings::Settings};

type Fail<T> = Result<T, String>;

const DAYS: i64 = 90;

// The tables an operation writes, whose dates are moved back with it
const SALE_TABLES: &[&str] = &[
    "sales_order",
    "sales_order_payment",
    "stock_movement",
    "financial_title",
    "financial_installment",
    "financial_transaction",
];
const CASH_TABLES: &[&str] = &["cash_session", "financial_transaction"];
const PURCHASE_TABLES: &[&str] = &[
    "purchase_order",
    "purchase_receipt",
    "stock_movement",
    "financial_title",
    "financial_installment",
    "financial_transaction",
];
const SERVICE_TABLES: &[&str] = &[
    "service_order",
    "service_order_status_history",
    "stock_movement",
    "financial_title",
    "financial_installment",
    "financial_transaction",
];

/// The choices of a demonstration company
#[derive(Clone, Debug)]
pub struct Options {
    /// The CNPJ of the company; a fictitious alphanumeric one (DEMO...) when not given
    pub cnpj: Option<String>,
    pub trade_name: String,
    /// The password of every user; a random one, printed once, when not given
    pub password: Option<String>,
    /// The e-mail of the owner; dono.<cnpj>@<email_domain> when not given
    pub owner_email: Option<String>,
    pub email_domain: String,
    /// The seed of the random choices: the same seed makes the same company
    pub seed: u64,
    pub images: bool,
}

impl Default for Options {
    fn default() -> Self {
        Options {
            cnpj: None,
            trade_name: "Loja Demo".into(),
            password: None,
            owner_email: None,
            email_domain: "demo.decisao.net".into(),
            seed: 2026,
            images: true,
        }
    }
}

impl Options {
    pub fn parse(args: &[String]) -> Fail<Options> {
        let mut options = Options::default();
        let mut args = args.iter();
        while let Some(arg) = args.next() {
            let mut value = || {
                args.next()
                    .cloned()
                    .ok_or_else(|| format!("{arg} needs a value"))
            };
            match arg.as_str() {
                "--cnpj" => options.cnpj = Some(value()?),
                "--trade-name" => options.trade_name = value()?,
                "--password" => options.password = Some(value()?),
                "--owner-email" => options.owner_email = Some(value()?),
                "--email-domain" => options.email_domain = value()?,
                "--seed" => {
                    options.seed = value()?
                        .parse()
                        .map_err(|_| "--seed needs a number".to_string())?
                }
                "--no-images" => options.images = false,
                other => return Err(format!("Unknown option {other}")),
            }
        }
        Ok(options)
    }
}

#[derive(Clone, Debug)]
pub struct DemoUser {
    pub role: String,
    pub name: String,
    pub email: String,
    pub user_id: String,
    token: String,
}

#[derive(Debug)]
pub struct Outcome {
    pub company_id: String,
    pub trade_name: String,
    pub password: String,
    pub users: Vec<DemoUser>,
    pub counts: BTreeMap<String, i64>,
}

#[derive(Clone)]
struct Item {
    id: String,
    cost: Decimal,
    category: &'static str,
}

// Category, the products (name, cost) of it and the brands they come in
type Line = (
    &'static str,
    &'static str,
    &'static [(&'static str, &'static str)],
);

const LINES: &[Line] = &[
    (
        "Celulares",
        "#1e88e5",
        &[
            ("Smartphone 128 GB", "899"),
            ("Smartphone 256 GB", "1290"),
            ("Smartphone 64 GB", "589"),
            ("Smartphone Pro 256 GB", "2390"),
        ],
    ),
    (
        "Capas e películas",
        "#8e24aa",
        &[
            ("Capa anti-impacto", "9.9"),
            ("Capa de silicone", "6.5"),
            ("Película de vidro 3D", "4.2"),
            ("Película de privacidade", "8.9"),
            ("Capa carteira", "14"),
        ],
    ),
    (
        "Carregadores e cabos",
        "#fb8c00",
        &[
            ("Carregador USB-C 20 W", "24"),
            ("Carregador turbo 33 W", "39"),
            ("Cabo USB-C 1 m", "8.5"),
            ("Cabo Lightning 1 m", "11"),
            ("Carregador veicular", "17"),
        ],
    ),
    (
        "Fones de ouvido",
        "#43a047",
        &[
            ("Fone Bluetooth TWS", "49"),
            ("Fone com fio P2", "12"),
            ("Headset gamer", "89"),
            ("Fone esportivo", "35"),
        ],
    ),
    (
        "Informática",
        "#3949ab",
        &[
            ("Notebook 15,6\" 8 GB", "2190"),
            ("Notebook 14\" 16 GB", "3290"),
            ("Monitor 24\" Full HD", "589"),
            ("Mini PC", "1190"),
        ],
    ),
    (
        "Periféricos",
        "#00897b",
        &[
            ("Mouse sem fio", "29"),
            ("Teclado USB", "32"),
            ("Kit teclado e mouse", "59"),
            ("Webcam Full HD", "99"),
            ("Mouse gamer", "69"),
        ],
    ),
    (
        "Armazenamento",
        "#6d4c41",
        &[
            ("Pendrive 64 GB", "19"),
            ("Cartão microSD 128 GB", "39"),
            ("SSD 480 GB", "149"),
            ("HD externo 1 TB", "259"),
        ],
    ),
    (
        "Redes",
        "#546e7a",
        &[
            ("Roteador Wi-Fi 6", "219"),
            ("Repetidor Wi-Fi", "79"),
            ("Cabo de rede 5 m", "12"),
            ("Switch 8 portas", "99"),
        ],
    ),
    (
        "Peças para celular",
        "#e53935",
        &[
            ("Tela para smartphone", "120"),
            ("Bateria para smartphone", "45"),
            ("Conector de carga", "15"),
            ("Alto-falante", "18"),
        ],
    ),
    (
        "Peças para notebook",
        "#d81b60",
        &[
            ("Teclado para notebook", "95"),
            ("Bateria para notebook", "160"),
            ("Memória RAM 8 GB", "119"),
            ("Cooler para notebook", "39"),
        ],
    ),
    (
        "Áudio e vídeo",
        "#fdd835",
        &[
            ("Caixa de som Bluetooth", "89"),
            ("Smart TV box", "159"),
            ("Cabo HDMI 2 m", "14"),
            ("Soundbar", "329"),
        ],
    ),
];

const BRANDS: [&str; 6] = ["Nexa", "Volt", "Áurea", "Kyra", "Orbix", "Lumen"];

const SERVICES: &[(&str, &str, &str)] = &[
    ("Troca de tela de smartphone", "120", "UN"),
    ("Troca de bateria de smartphone", "80", "UN"),
    ("Troca de conector de carga", "90", "UN"),
    ("Formatação com backup", "150", "UN"),
    ("Limpeza interna de notebook", "130", "UN"),
    ("Troca de teclado de notebook", "100", "UN"),
    ("Instalação de SSD e sistema", "120", "UN"),
    ("Diagnóstico técnico", "60", "UN"),
    ("Remoção de vírus", "90", "UN"),
    ("Configuração de rede Wi-Fi", "110", "UN"),
    ("Recuperação de dados", "350", "UN"),
    ("Atualização de software", "50", "UN"),
    ("Troca de pasta térmica", "70", "UN"),
    ("Reparo em placa", "250", "UN"),
    ("Instalação de programas", "60", "UN"),
    ("Hora técnica em campo", "120", "HR"),
    ("Hora técnica remota", "90", "HR"),
    ("Banho químico", "140", "UN"),
    ("Troca de alto-falante", "70", "UN"),
    ("Montagem de computador", "180", "UN"),
];

const EQUIPMENTS: &[(&str, &str, &str, &str)] = &[
    (
        "Celular",
        "Smartphone Kyra K5",
        "Tela trincada após queda",
        "Peças para celular",
    ),
    (
        "Celular",
        "Smartphone Orbix X2",
        "Bateria descarrega rápido",
        "Peças para celular",
    ),
    (
        "Celular",
        "Smartphone Nexa N10",
        "Não carrega",
        "Peças para celular",
    ),
    (
        "Notebook",
        "Notebook Lumen L14",
        "Superaquecendo e desligando",
        "Peças para notebook",
    ),
    (
        "Notebook",
        "Notebook Volt V15",
        "Teclado com teclas falhando",
        "Peças para notebook",
    ),
    (
        "Notebook",
        "Notebook Áurea A3",
        "Muito lento",
        "Peças para notebook",
    ),
    ("Tablet", "Tablet Nexa T8", "Não liga", "Peças para celular"),
];

/// Makes the company through the API at base, writing to db only to move dates, read the
/// invitation links and delete the held e-mails
pub async fn run(base: &str, db: Db, options: Options, verbose: bool) -> Fail<Outcome> {
    let mut seed = Seed {
        http: reqwest::Client::new(),
        base: base.trim_end_matches('/').to_string(),
        db,
        random: StdRng::seed_from_u64(options.seed),
        options,
        verbose,
        counts: BTreeMap::new(),
        emails: Vec::new(),
        today: ids::today(),
        tenant: String::new(),
        password: String::new(),
        users: BTreeMap::new(),
        matriz: String::new(),
        filial: String::new(),
        warehouse_matriz: String::new(),
        warehouse_reserve: String::new(),
        warehouse_filial: String::new(),
        products: Vec::new(),
        services: Vec::new(),
        customers: Vec::new(),
        suppliers: Vec::new(),
        methods: HashMap::new(),
        cash_account: String::new(),
        bank_account: String::new(),
        card_account: String::new(),
        stock: HashMap::new(),
    };
    seed.run().await
}

struct Seed {
    http: reqwest::Client,
    base: String,
    db: Db,
    random: StdRng,
    options: Options,
    verbose: bool,
    counts: BTreeMap<String, i64>,
    emails: Vec<String>,
    today: NaiveDate,
    tenant: String,
    password: String,
    // ---- what the seed made
    users: BTreeMap<String, DemoUser>,
    matriz: String,
    filial: String,
    warehouse_matriz: String,
    warehouse_reserve: String,
    warehouse_filial: String,
    products: Vec<Item>,
    services: Vec<Item>,
    customers: Vec<String>,
    suppliers: Vec<String>,
    methods: HashMap<String, String>,
    cash_account: String,
    bank_account: String,
    card_account: String,
    stock: HashMap<(String, String), Decimal>,
}

impl Seed {
    async fn run(&mut self) -> Fail<Outcome> {
        self.password = self
            .options
            .password
            .clone()
            .unwrap_or_else(random_password);
        let password = &self.password;
        if password.chars().count() < 8
            || !password.chars().any(char::is_alphabetic)
            || !password.chars().any(|c| c.is_ascii_digit())
        {
            return Err("The password needs at least 8 characters, a letter and a number.".into());
        }
        let cnpj = match &self.options.cnpj {
            Some(given) => documents::normalize_cnpj(given),
            None => {
                let digits = self.random_text(4, "0123456789");
                cnpj(&format!("DEMO{digits}0001"))
            }
        };
        if !documents::is_valid_cnpj(&cnpj) {
            return Err(format!(
                "Invalid CNPJ: {}",
                self.options.cnpj.as_deref().unwrap_or(&cnpj)
            ));
        }
        let start = self.moment(-DAYS - 5, 9, 0);
        let result = self.operate_all(&cnpj, start).await;
        let deleted = self.delete_mail().await;
        result?;
        deleted?;
        Ok(Outcome {
            company_id: self.tenant.clone(),
            trade_name: self.options.trade_name.clone(),
            password: self.password.clone(),
            users: self.users.values().cloned().collect(),
            counts: self.counts.clone(),
        })
    }

    async fn operate_all(&mut self, cnpj: &str, start: DateTime<Utc>) -> Fail<()> {
        let since = self.mark();
        self.setup(cnpj).await?;
        self.moved(since, start, None).await?;
        self.operate().await?;
        self.bills().await?;
        self.settle().await?;
        self.finish().await
    }

    // ---- the company, its people and its registers
    async fn setup(&mut self, cnpj: &str) -> Fail<()> {
        let domain = self.options.email_domain.clone();
        let slug = cnpj.to_lowercase();
        let owner_email = self
            .options
            .owner_email
            .clone()
            .unwrap_or_else(|| format!("dono.{slug}@{domain}"))
            .to_lowercase();
        self.emails.push(owner_email.clone());
        let trade_name = self.options.trade_name.clone();
        let body = json!({
            "user": {"name": "Helena Duarte", "email": owner_email, "password": self.password, "phone": "11987650000", "acceptTerms": true},
            "company": {
                "cnpj": cnpj,
                "legalName": format!("{trade_name} Comércio e Serviços LTDA"),
                "tradeName": trade_name,
                "taxRegime": "simples_nacional",
                "phone": "1133330000",
                "address": {"zipCode": "01310100", "street": "Avenida Paulista", "number": "1000", "district": "Bela Vista", "city": "São Paulo", "state": "SP"},
            },
        });
        let (status, text) = self
            .request(Method::POST, "/v1/auth/signup", Some(&body), None)
            .await?;
        if status == 409 {
            return Err(format!(
                "The company {cnpj} or the e-mail {owner_email} is already registered."
            ));
        }
        let signup = expect(&Method::POST, "/v1/auth/signup", 201, status, &text)?;
        self.tenant = s(&signup, "company.id")?;
        self.users.insert(
            "owner".into(),
            DemoUser {
                role: "owner".into(),
                name: "Helena Duarte".into(),
                email: owner_email,
                user_id: s(&signup, "user.id")?,
                token: s(&signup, "accessToken")?,
            },
        );
        self.log(&format!("Company {} ({trade_name})", self.tenant));

        let roles: HashMap<String, String> = list(&self.get("/v1/roles?size=100").await?)
            .iter()
            .map(|r| Ok((s(r, "code")?, s(r, "id")?)))
            .collect::<Fail<_>>()?;
        for (role, name) in [
            ("admin", "Rafael Moreira"),
            ("manager", "Patrícia Lima"),
            ("seller", "Bruno Carvalho"),
            ("technician", "Diego Martins"),
            ("stock_keeper", "Marcos Pereira"),
            ("finance", "Juliana Rocha"),
        ] {
            let email = format!("{}.{slug}@{domain}", role.replace('_', "."));
            self.emails.push(email.clone());
            let invite = json!({"email": email, "name": name, "roleIds": [roles.get(role)]});
            self.post("/v1/users/invitations", &invite).await?;
            let token = self.invitation_token(&email).await?;
            let accept = json!({"name": name, "password": self.password});
            let accepted = self
                .send(
                    Method::POST,
                    &format!("/v1/auth/invitations/{token}/accept"),
                    Some(&accept),
                    None,
                    200,
                )
                .await?;
            self.users.insert(
                role.into(),
                DemoUser {
                    role: role.into(),
                    name: name.into(),
                    email,
                    user_id: s(&accepted, "user.id")?,
                    token: s(&accepted, "accessToken")?,
                },
            );
        }
        self.count("users", self.users.len() as i64);

        // Stores and warehouses: the head office (from the signup) with a reserve, and a branch
        self.matriz = s(&self.get("/v1/stores").await?, "[0].id")?;
        self.warehouse_matriz = s(&self.get("/v1/warehouses?isDefault=true").await?, "[0].id")?;
        let reserve = json!({"storeId": self.matriz, "code": "D02", "name": "Reserva"});
        self.warehouse_reserve = s(&self.post("/v1/warehouses", &reserve).await?, "id")?;
        let branch =
            json!({"name": "Filial Centro", "cnpj": self::cnpj(&format!("{}0002", &cnpj[..8]))});
        self.filial = s(&self.post("/v1/stores", &branch).await?, "id")?;
        // A new store comes with its default warehouse
        let path = format!("/v1/warehouses?storeId={}&isDefault=true", self.filial);
        self.warehouse_filial = s(&self.get(&path).await?, "[0].id")?;
        self.count("stores", 2);
        self.count("warehouses", 3);

        for each in list(&self.get("/v1/payment-methods?size=100").await?) {
            self.methods
                .entry(s(each, "kind")?)
                .or_insert(s(each, "id")?);
        }
        for each in list(&self.get("/v1/financial-accounts?size=100").await?) {
            match s(each, "kind")?.as_str() {
                "cash" => self.cash_account = s(each, "id")?,
                "checking" => self.bank_account = s(each, "id")?,
                "card_receivables" => self.card_account = s(each, "id")?,
                _ => {}
            }
        }
        let capital = json!({
            "accountId": self.bank_account,
            "direction": "credit",
            "amount": "60000.00",
            "description": "Aporte inicial dos sócios",
            "categoryId": self.financial_category("1.03").await?,
        });
        self.post("/v1/financial-transactions", &capital).await?;

        self.partners().await?;
        self.catalog().await?;
        self.initial_stock().await
    }

    async fn partners(&mut self) -> Fail<()> {
        const FIRST: [&str; 24] = [
            "Ana", "Carlos", "Mariana", "João", "Fernanda", "Lucas", "Beatriz", "Pedro", "Camila",
            "Rafael", "Larissa", "Gustavo", "Aline", "Thiago", "Vanessa", "Rodrigo", "Priscila",
            "Felipe", "Tatiane", "André", "Renata", "Eduardo", "Simone", "Leandro",
        ];
        const LAST: [&str; 12] = [
            "Souza", "Oliveira", "Santos", "Almeida", "Ferreira", "Ribeiro", "Gomes", "Barbosa",
            "Araújo", "Cardoso", "Teixeira", "Mendes",
        ];
        const STREETS: [&str; 8] = [
            "Rua Augusta",
            "Rua da Consolação",
            "Rua Vergueiro",
            "Avenida Brigadeiro Luís Antônio",
            "Rua Teodoro Sampaio",
            "Rua Domingos de Morais",
            "Avenida Rebouças",
            "Rua Haddock Lobo",
        ];
        const DOCUMENT: &str = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        for i in 0..26 {
            let name = format!(
                "{} {} {}",
                FIRST[i % FIRST.len()],
                self.pick(&LAST),
                self.pick(&LAST)
            );
            let body = json!({
                "personType": "individual",
                "name": name,
                "isCustomer": true,
                "phone": format!("119{}", self.random_text(8, "0123456789")),
                "email": format!("{}@example.com", slug(&name)),
                "addresses": [{
                    "street": self.pick(&STREETS),
                    "number": self.random.random_range(10..3000).to_string(),
                    "district": "Centro",
                    "city": "São Paulo",
                    "state": "SP",
                    "zipCode": format!("01{}", self.random_text(6, "0123456789")),
                    "isDefault": true,
                }],
            });
            let id = s(&self.post("/v1/partners", &body).await?, "id")?;
            self.customers.push(id);
        }
        for name in [
            "Clínica Bem Estar",
            "Escritório Contábil Prisma",
            "Escola Nova Geração",
            "Imobiliária Horizonte",
        ] {
            let body = json!({
                "personType": "company",
                "name": format!("{name} LTDA"),
                "tradeName": name,
                "document": cnpj(&format!("DM{}0001", self.random_text(6, DOCUMENT))),
                "isCustomer": true,
                "phone": format!("1131{}", self.random_text(6, "0123456789")),
                "email": format!("contato@{}.example.com", slug(name)),
            });
            let id = s(&self.post("/v1/partners", &body).await?, "id")?;
            self.customers.push(id);
        }
        for name in [
            "Distribuidora Conecta",
            "Atacado Mobile Center",
            "TecnoParts Importação",
            "Info Supply Distribuidora",
            "Acessórios Brasil Atacado",
            "Rede & Cabos Distribuidora",
            "Som e Imagem Atacadista",
            "Peças Express",
        ] {
            let body = json!({
                "personType": "company",
                "name": format!("{name} LTDA"),
                "tradeName": name,
                "document": cnpj(&format!("DM{}0001", self.random_text(6, DOCUMENT))),
                "isSupplier": true,
                "phone": format!("1140{}", self.random_text(6, "0123456789")),
                "email": format!("vendas@{}.example.com", slug(name)),
            });
            let id = s(&self.post("/v1/partners", &body).await?, "id")?;
            self.suppliers.push(id);
        }
        self.count("customers", self.customers.len() as i64);
        self.count("suppliers", self.suppliers.len() as i64);
        Ok(())
    }

    async fn catalog(&mut self) -> Fail<()> {
        let units: HashMap<String, String> = list(&self.get("/v1/units?size=100").await?)
            .iter()
            .map(|u| Ok((s(u, "code")?, s(u, "id")?)))
            .collect::<Fail<_>>()?;
        let unit = |code: &str| {
            units
                .get(code)
                .cloned()
                .ok_or_else(|| format!("No unit {code}"))
        };
        let mut brands = Vec::new();
        for brand in BRANDS {
            brands.push(s(
                &self.post("/v1/brands", &json!({"name": brand})).await?,
                "id",
            )?);
        }
        let mut sku = 0;
        for (line, (category, color, items)) in LINES.iter().enumerate() {
            let created = self
                .post("/v1/product-categories", &json!({"name": category}))
                .await?;
            let category_id = s(&created, "id")?;
            self.category_image(&category_id, category, color).await?;
            // Each product in two or three brands, until the category has its share of the 150
            let share = 150 / LINES.len() + usize::from(line < 150 % LINES.len());
            let mut i = 0;
            while self
                .products
                .iter()
                .filter(|p| p.category == *category)
                .count()
                < share
            {
                let (name, cost) = items[i % items.len()];
                let cost = dec(cost);
                let brand = (i / items.len() + line) % BRANDS.len();
                let price = round(cost * self.factor(1.6, 0.6));
                let unit_cost = round(cost * self.factor(0.92, 0.16));
                sku += 1;
                let body = json!({
                    "sku": format!("P{sku:04}"),
                    "barcode": gtin(&format!("200{sku:09}")),
                    "name": format!("{name} {}", BRANDS[brand]),
                    "categoryId": category_id,
                    "brandId": brands[brand],
                    "unitId": unit("UN")?,
                    "salePrice": money(price),
                    "costPrice": money(unit_cost),
                    "minStock": if cost > Decimal::from(500) { "2" } else { "5" },
                });
                let created = self.post("/v1/products", &body).await?;
                self.products.push(Item {
                    id: s(&created, "id")?,
                    cost: unit_cost,
                    category,
                });
                if self.products.len() == 150 {
                    break;
                }
                i += 1;
            }
        }
        let category = "Serviços técnicos";
        let created = self
            .post("/v1/product-categories", &json!({"name": category}))
            .await?;
        let services_category = s(&created, "id")?;
        self.category_image(&services_category, category, "#757575")
            .await?;
        for (name, price, code) in SERVICES {
            let body = json!({
                "sku": format!("S{:03}", self.services.len() + 1),
                "name": name,
                "kind": "service",
                "categoryId": services_category,
                "unitId": unit(code)?,
                "salePrice": money(dec(price)),
            });
            let created = self.post("/v1/products", &body).await?;
            self.services.push(Item {
                id: s(&created, "id")?,
                cost: Decimal::ZERO,
                category,
            });
        }
        self.count("categories", LINES.len() as i64 + 1);
        self.count("products", self.products.len() as i64);
        self.count("services", self.services.len() as i64);
        Ok(())
    }

    async fn category_image(&mut self, id: &str, name: &str, color: &str) -> Fail<()> {
        if !self.options.images {
            return Ok(());
        }
        let png = category_png(name, color)?;
        let part = reqwest::multipart::Part::bytes(png)
            .file_name("categoria.png")
            .mime_str("image/png")
            .map_err(|e| e.to_string())?;
        let path = format!("/v1/product-categories/{id}/image");
        let response = self
            .http
            .put(format!("{}{path}", self.base))
            .bearer_auth(&self.users["owner"].token)
            .header("accept", "application/json")
            .multipart(reqwest::multipart::Form::new().part("file", part))
            .send()
            .await
            .map_err(|e| format!("PUT {path}: {e}"))?;
        let status = response.status().as_u16();
        let text = response.text().await.unwrap_or_default();
        expect(&Method::PUT, &path, 200, status, &text).map(|_| ())
    }

    async fn initial_stock(&mut self) -> Fail<()> {
        let mut matriz = Vec::new();
        let mut reserve = Vec::new();
        let mut filial = Vec::new();
        let (wm, wr, wf) = (
            self.warehouse_matriz.clone(),
            self.warehouse_reserve.clone(),
            self.warehouse_filial.clone(),
        );
        for product in self.products.clone() {
            let expensive = product.cost > Decimal::from(500);
            let quantity = if expensive {
                self.random.random_range(4..10)
            } else {
                self.random.random_range(20..60)
            };
            matriz.push(self.line(&wm, &product, quantity));
            if self.random.random_range(0..3) == 0 {
                let quantity = if expensive {
                    self.random.random_range(2..5)
                } else {
                    self.random.random_range(10..30)
                };
                reserve.push(self.line(&wr, &product, quantity));
            }
            if self.random.random_range(0..2) == 0 {
                let quantity = if expensive {
                    self.random.random_range(2..6)
                } else {
                    self.random.random_range(8..25)
                };
                filial.push(self.line(&wf, &product, quantity));
            }
        }
        let lines = (matriz.len() + reserve.len() + filial.len()) as i64;
        for (warehouse, items) in [(wm, matriz), (wr, reserve), (wf, filial)] {
            let body = json!({"warehouseId": warehouse, "reason": "initial", "notes": "Saldo inicial da implantação", "items": items});
            self.post("/v1/stock/adjustments", &body).await?;
        }
        self.count("initialStockLines", lines);
        Ok(())
    }

    fn line(&mut self, warehouse: &str, product: &Item, quantity: i32) -> Value {
        self.stock.insert(
            (warehouse.to_string(), product.id.clone()),
            Decimal::from(quantity),
        );
        json!({"productId": product.id, "quantity": quantity.to_string(), "unitCost": money(product.cost)})
    }

    // ---- 90 days: purchases, sales at both stores and service orders, in their order
    async fn operate(&mut self) -> Fail<()> {
        // The store opens Monday to Saturday
        let open: Vec<i64> = (-DAYS..=0)
            .filter(|d| self.day(*d).weekday() != Weekday::Sun)
            .collect();
        let purchase_days: HashSet<i64> = (0..15).map(|i| open[i * open.len() / 15]).collect();
        let service_days: Vec<i64> = (0..40).map(|_| self.pick(&open)).collect();
        // 200 sales: busier on Saturdays and as the store gets known
        let weights: Vec<f64> = open
            .iter()
            .map(|d| {
                let saturday = if self.day(*d).weekday() == Weekday::Sat {
                    1.6
                } else {
                    1.0
                };
                saturday
                    * (0.7 + 0.6 * (d + DAYS) as f64 / DAYS as f64)
                    * (0.6 + 0.8 * self.random.random::<f64>())
            })
            .collect();
        let sum: f64 = weights.iter().sum();
        let shares: Vec<f64> = weights.iter().map(|w| 200.0 * w / sum).collect();
        let mut sales: Vec<i64> = shares.iter().map(|v| *v as i64).collect();
        let mut fractions: Vec<(f64, usize)> = shares
            .iter()
            .enumerate()
            .map(|(i, v)| (v % 1.0, i))
            .collect();
        fractions.sort_by(|a, b| b.0.total_cmp(&a.0));
        let missing = (200 - sales.iter().sum::<i64>()) as usize;
        for (_, i) in fractions.into_iter().take(missing) {
            sales[i] += 1;
        }
        for (i, day) in open.iter().copied().enumerate() {
            if purchase_days.contains(&day) {
                let minute = self.random.random_range(0..50);
                let when = self.moment(day, 8, minute);
                let since = self.mark();
                self.purchase().await?;
                self.moved(since, when, Some(PURCHASE_TABLES)).await?;
            }
            if sales[i] > 0 {
                self.sales_day(day, sales[i]).await?;
            }
            for _ in service_days.iter().filter(|d| **d == day) {
                let (hour, minute) = (
                    self.random.random_range(9..18),
                    self.random.random_range(0..60),
                );
                let when = self.moment(day, hour, minute);
                let since = self.mark();
                self.service_order(day).await?;
                self.moved(since, when, Some(SERVICE_TABLES)).await?;
            }
        }
        Ok(())
    }

    async fn sales_day(&mut self, day: i64, count: i64) -> Fail<()> {
        // The seller at the head office, the manager at the branch, each with a cash session
        let operators = [
            ("seller", self.matriz.clone(), self.warehouse_matriz.clone()),
            (
                "manager",
                self.filial.clone(),
                self.warehouse_filial.clone(),
            ),
        ];
        let mut sessions = HashMap::new();
        for (user, store, _) in &operators {
            let when = self.moment(day, 8, 30);
            let since = self.mark();
            let body = json!({"storeId": store, "financialAccountId": self.cash_account, "openingAmount": "150.00"});
            let session = self
                .send(
                    Method::POST,
                    "/v1/cash-sessions/open",
                    Some(&body),
                    Some(user),
                    201,
                )
                .await?;
            sessions.insert(store.clone(), s(&session, "id")?);
            self.moved(since, when, Some(CASH_TABLES)).await?;
        }
        let mut minutes: Vec<u32> = (0..count)
            .map(|_| self.random.random_range(9 * 60..19 * 60))
            .collect();
        minutes.sort();
        for minute in minutes {
            let (user, store, warehouse) = if self.random.random_range(0..3) < 2 {
                &operators[0]
            } else {
                &operators[1]
            };
            let when = self.moment(day, minute / 60, minute % 60);
            let since = self.mark();
            self.sale(user, store, warehouse).await?;
            self.moved(since, when, Some(SALE_TABLES)).await?;
        }
        for (user, store, _) in &operators {
            let when = self.moment(day, 19, 10);
            let since = self.mark();
            let session = &sessions[store];
            let summary = self
                .send(
                    Method::GET,
                    &format!("/v1/cash-sessions/{session}/summary"),
                    None,
                    Some(user),
                    200,
                )
                .await?;
            let body = json!({"closingAmountDeclared": s(&summary, "expected")?});
            self.send(
                Method::POST,
                &format!("/v1/cash-sessions/{session}/close"),
                Some(&body),
                Some(user),
                200,
            )
            .await?;
            self.moved(since, when, Some(CASH_TABLES)).await?;
        }
        self.count("cashSessions", 2);
        Ok(())
    }

    async fn sale(&mut self, seller: &str, store: &str, warehouse: &str) -> Fail<()> {
        let available: Vec<Item> = self
            .products
            .iter()
            .filter(|p| self.available(warehouse, &p.id) >= Decimal::ONE)
            .cloned()
            .collect();
        let how_many = self.random.random_range(1..4);
        let mut items = Vec::new();
        let mut sold = Vec::new();
        for product in self.distinct(available, how_many) {
            let quantity = if product.cost > Decimal::from(300) {
                1
            } else {
                let most =
                    i64::try_from(self.available(warehouse, &product.id).trunc()).unwrap_or(1);
                Ord::min(self.random.random_range(1..4), most)
            };
            let mut item = json!({"productId": product.id, "quantity": quantity.to_string()});
            if self.random.random_range(0..8) == 0 {
                item["discountPercent"] = json!("5");
            }
            items.push(item);
            sold.push((product.id.clone(), Decimal::from(quantity)));
        }
        if items.is_empty() {
            return Ok(());
        }
        let customer = if self.random.random_range(0..10) < 4 {
            Some(self.pick(&self.customers.clone()))
        } else {
            None
        };
        let channel = if self.random.random_range(0..10) < 7 {
            "counter"
        } else {
            self.pick(&["phone", "online", "mobile"])
        };
        let mut body =
            json!({"storeId": store, "customerId": customer, "channel": channel, "items": items});
        // A few quotes that were never closed (older ones expire), the rest sold at once
        if self.random.random_range(0..14) == 0 {
            let quote = self
                .send(
                    Method::POST,
                    "/v1/sales-orders",
                    Some(&body),
                    Some(seller),
                    201,
                )
                .await?;
            let path = format!("/v1/sales-orders/{}/quote", s(&quote, "id")?);
            self.send(Method::POST, &path, None, Some(seller), 200)
                .await?;
            self.count("salesOrders", 1);
            self.count("quotes", 1);
            return Ok(());
        }
        let calculated = self
            .send(
                Method::POST,
                "/v1/sales-orders/calculate",
                Some(&body),
                Some(seller),
                200,
            )
            .await?;
        let total = dec(&s(&calculated, "total")?);
        let roll = self.random.random_range(0..100);
        let method = |kind: &str| self.methods.get(kind).cloned().unwrap_or_default();
        let payment = match roll {
            0..30 => {
                let received = (total / Decimal::TEN).ceil() * Decimal::TEN;
                json!({"paymentMethodId": method("cash"), "amount": money(total), "receivedAmount": money(received)})
            }
            30..60 => json!({"paymentMethodId": method("pix"), "amount": money(total)}),
            60..75 => json!({"paymentMethodId": method("debit_card"), "amount": money(total)}),
            75..93 => {
                let installments = if total > Decimal::from(300) {
                    self.random.random_range(1..7)
                } else {
                    1
                };
                json!({"paymentMethodId": method("credit_card"), "amount": money(total), "installments": installments})
            }
            _ if customer.is_none() => {
                json!({"paymentMethodId": method("credit_card"), "amount": money(total), "installments": 1})
            }
            _ => {
                let installments = self.random.random_range(2..5);
                json!({"paymentMethodId": method("store_credit"), "amount": money(total), "installments": installments})
            }
        };
        body["complete"] = json!(true);
        body["payments"] = json!([payment]);
        let sale = self
            .send(
                Method::POST,
                "/v1/sales-orders",
                Some(&body),
                Some(seller),
                201,
            )
            .await?;
        self.count("salesOrders", 1);
        for (product, quantity) in &sold {
            *self
                .stock
                .entry((warehouse.to_string(), product.clone()))
                .or_default() -= quantity;
        }
        // Now and then a return on the same day (not of store credit, whose title would be paid later)
        if self.random.random_range(0..40) == 0 && roll < 93 {
            let path = format!("/v1/sales-orders/{}/cancel", s(&sale, "id")?);
            let body = json!({"reason": "Devolução do cliente"});
            self.send(Method::POST, &path, Some(&body), Some("manager"), 200)
                .await?;
            for (product, quantity) in &sold {
                *self
                    .stock
                    .entry((warehouse.to_string(), product.clone()))
                    .or_default() += quantity;
            }
            self.count("cancelledSales", 1);
        }
        Ok(())
    }

    async fn purchase(&mut self) -> Fail<()> {
        // What is lowest at the head office, from one supplier
        let warehouse = self.warehouse_matriz.clone();
        let mut low = self.products.clone();
        low.sort_by_key(|p| {
            let per = if p.cost > Decimal::from(500) { 1 } else { 5 };
            self.available(&warehouse, &p.id) / Decimal::from(per)
        });
        let take = self.random.random_range(6..12);
        let mut items = Vec::new();
        let mut bought = Vec::new();
        for product in low.into_iter().take(take) {
            let quantity = if product.cost > Decimal::from(500) {
                self.random.random_range(3..6)
            } else {
                self.random.random_range(15..40)
            };
            let unit_cost = round(product.cost * self.factor(0.95, 0.1));
            items.push(json!({"productId": product.id, "quantity": quantity.to_string(), "unitCost": money(unit_cost)}));
            bought.push((product.id, Decimal::from(quantity)));
        }
        let supplier = self.pick(&self.suppliers.clone());
        let freight = Decimal::from(self.random.random_range(0..4) * 25);
        let body = json!({"supplierId": supplier, "storeId": self.matriz, "freightAmount": money(freight), "items": items});
        let order = s(&self.post("/v1/purchase-orders", &body).await?, "id")?;
        self.send(
            Method::POST,
            &format!("/v1/purchase-orders/{order}/send"),
            None,
            Some("owner"),
            200,
        )
        .await?;
        let receipt = self
            .send(
                Method::POST,
                &format!("/v1/purchase-orders/{order}/receive"),
                None,
                Some("owner"),
                201,
            )
            .await?;
        let invoice = json!({
            "invoiceNumber": self.random.random_range(1000..99999).to_string(),
            "invoiceDate": self.today.to_string(),
        });
        let path = format!("/v1/purchase-receipts/{}/confirm", s(&receipt, "id")?);
        self.send(Method::POST, &path, Some(&invoice), Some("owner"), 200)
            .await?;
        for (product, quantity) in bought {
            *self.stock.entry((warehouse.clone(), product)).or_default() += quantity;
        }
        self.count("purchaseOrders", 1);
        Ok(())
    }

    async fn service_order(&mut self, day: i64) -> Fail<()> {
        let (kind, model, issue, part_category) = self.pick(EQUIPMENTS);
        let candidates: Vec<Item> = self
            .products
            .iter()
            .filter(|p| {
                p.category == part_category
                    && self.available(&self.warehouse_matriz, &p.id) >= Decimal::ONE
            })
            .cloned()
            .collect();
        let part = self.distinct(candidates, 1).into_iter().next();
        let labor = self.services[self.random.random_range(0..15)].clone();
        let mut items = vec![json!({"productId": labor.id, "quantity": "1"})];
        let with_part = match &part {
            Some(part) if self.random.random_range(0..4) > 0 => {
                items.push(json!({"productId": part.id, "quantity": "1"}));
                true
            }
            _ => false,
        };
        let body = json!({
            "customerId": self.pick(&self.customers.clone()),
            "storeId": self.matriz,
            "technicianId": self.users["technician"].user_id,
            "priority": self.pick(&["normal", "normal", "normal", "high", "low", "urgent"]),
            "reportedIssue": issue,
            "equipments": [{"equipmentType": kind, "model": model, "serialNumber": format!("SN{}", self.random_text(8, "0123456789ABCDEF"))}],
            "items": items,
        });
        let order = self.post("/v1/service-orders", &body).await?;
        let id = s(&order, "id")?;
        // How far it went depends on its age: the old ones were delivered
        let age = -day;
        let target = if age > 20 {
            match self.random.random_range(0..10) {
                0 => "cancelled",
                1 => "completed",
                _ => "delivered",
            }
        } else if age > 7 {
            self.pick(&[
                "delivered",
                "delivered",
                "completed",
                "in_progress",
                "awaiting_parts",
            ])
        } else {
            self.pick(&[
                "open",
                "diagnosing",
                "awaiting_approval",
                "approved",
                "in_progress",
                "completed",
            ])
        };
        if target == "cancelled" {
            let body = json!({"reason": "Cliente desistiu do reparo"});
            self.post_ok(&format!("/v1/service-orders/{id}/cancel"), &body)
                .await?;
        } else if target != "open" {
            self.status(&id, "diagnosing").await?;
            if target != "diagnosing" {
                self.status(&id, "awaiting_approval").await?;
                if target != "awaiting_approval" {
                    let channel = self.pick(&["whatsapp", "telefone", "presencial"]);
                    let body = json!({"approved": true, "approvedByName": s(&order, "contactName")?, "channel": channel});
                    self.post_ok(&format!("/v1/service-orders/{id}/approval"), &body)
                        .await?;
                    if target != "approved" {
                        self.status(&id, "in_progress").await?;
                        if target == "awaiting_parts" {
                            self.status(&id, "awaiting_parts").await?;
                        } else if target == "completed" || target == "delivered" {
                            let body = json!({"diagnosis": "Defeito confirmado na avaliação", "solution": "Reparo realizado e testado", "warrantyDays": 90});
                            let done = self
                                .post_ok(&format!("/v1/service-orders/{id}/complete"), &body)
                                .await?;
                            if let Some(part) = part.as_ref().filter(|_| with_part) {
                                *self
                                    .stock
                                    .entry((self.warehouse_matriz.clone(), part.id.clone()))
                                    .or_default() -= Decimal::ONE;
                            }
                            if target == "delivered" {
                                let kind = self.pick(&["pix", "pix", "debit_card", "credit_card"]);
                                let method = self.methods.get(kind).cloned().unwrap_or_default();
                                let body = json!({"payments": [{"paymentMethodId": method, "amount": s(&done, "total")?}]});
                                self.post_ok(&format!("/v1/service-orders/{id}/deliver"), &body)
                                    .await?;
                            }
                        }
                    }
                }
            }
        }
        self.count("serviceOrders", 1);
        self.count(&format!("serviceOrders.{target}"), 1);
        Ok(())
    }

    async fn status(&mut self, id: &str, status: &str) -> Fail<Value> {
        self.post_ok(
            &format!("/v1/service-orders/{id}/status"),
            &json!({"status": status}),
        )
        .await
    }

    // ---- the monthly bills, paid on their due dates except the last energy bill
    async fn bills(&mut self) -> Fail<()> {
        let bills: [(&str, &str, &str, u64); 5] = [
            ("2.05", "Aluguel da loja", "4800", 10),
            ("2.06", "Energia elétrica", "0", 15),
            ("2.08", "Internet e telefone", "249.90", 20),
            ("2.03", "Folha de pagamento", "14200", 5),
            ("2.09", "Impostos (DAS)", "0", 20),
        ];
        let mut categories: HashMap<&str, String> = HashMap::new();
        let this_month = self.today.with_day(1).unwrap_or(self.today);
        for back in (0..=3).rev() {
            let first = this_month - Months::new(back);
            for (code, description, amount, due_day) in bills {
                if !categories.contains_key(code) {
                    let id = self.financial_category(code).await?;
                    categories.insert(code, id);
                }
                let amount = dec(amount);
                let value = if amount > Decimal::ZERO {
                    amount
                } else if code == "2.06" {
                    round(Decimal::from(650 + self.random.random_range(0..300)))
                } else {
                    round(Decimal::from(1400 + self.random.random_range(0..900)))
                };
                let due = first + Days::new(due_day - 1);
                let body = json!({
                    "kind": "payable",
                    "description": format!("{description} {}", first.format("%m/%Y")),
                    "categoryId": categories[code],
                    "issueDate": first.to_string(),
                    "competenceDate": first.to_string(),
                    "totalAmount": money(value),
                    "installments": [{"dueDate": due.to_string(), "amount": money(value)}],
                });
                let title = self.post("/v1/financial-titles", &body).await?;
                let last_energy =
                    code == "2.06" && due < self.today && due >= self.today - Days::new(30);
                if due < self.today && !last_energy {
                    let path = format!(
                        "/v1/financial-installments/{}/settle",
                        s(&title, "installments[0].id")?
                    );
                    let body = json!({"accountId": self.bank_account, "paidAt": due.to_string()});
                    self.post_ok(&path, &body).await?;
                }
                self.count("bills", 1);
            }
        }
        Ok(())
    }

    // ---- what fell due: card receivables arrive, most store credit and supplier bills are paid
    async fn settle(&mut self) -> Fail<()> {
        let overdue = self
            .get("/v1/financial-installments?overdue=true&size=10000")
            .await?;
        let store_credit = self.methods.get("store_credit").cloned();
        let cards = [
            self.methods.get("credit_card"),
            self.methods.get("debit_card"),
        ]
        .into_iter()
        .flatten()
        .cloned()
        .collect::<Vec<_>>();
        for each in list(&overdue) {
            let source = s(each, "sourceType")?;
            let method = each["paymentMethodId"].as_str().map(str::to_string);
            let pay = match source.as_str() {
                "purchase_receipt" => self.random.random_range(0..10) < 9,
                "sales_order" | "service_order" if method.is_some() && method == store_credit => {
                    self.random.random_range(0..10) < 7
                }
                "sales_order" | "service_order" => true,
                _ => false,
            };
            let account = if method.as_ref().is_some_and(|m| cards.contains(m))
                && !self.card_account.is_empty()
            {
                self.card_account.clone()
            } else {
                self.bank_account.clone()
            };
            if pay {
                let path = format!("/v1/financial-installments/{}/settle", s(each, "id")?);
                let body = json!({"accountId": account, "paidAt": s(each, "dueDate")?});
                self.post_ok(&path, &body).await?;
                self.count("settledInstallments", 1);
            }
        }
        Ok(())
    }

    async fn finish(&mut self) -> Fail<()> {
        // The last movement of each balance, now in the past
        let tx = self
            .db
            .begin(&self.tenant)
            .await
            .map_err(|e| e.to_string())?;
        let last = Query::select()
            .expr(stock_movement::Column::OccurredAt.max())
            .from(stock_movement::Entity)
            .and_where(
                Expr::col((stock_movement::Entity, stock_movement::Column::ProductId))
                    .equals((stock_balance::Entity, stock_balance::Column::ProductId)),
            )
            .and_where(
                Expr::col((stock_movement::Entity, stock_movement::Column::WarehouseId))
                    .equals((stock_balance::Entity, stock_balance::Column::WarehouseId)),
            )
            .to_owned();
        stock_balance::Entity::update_many()
            .col_expr(stock_balance::Column::LastMovementAt, last.into())
            .filter(stock_balance::Column::LastMovementAt.is_not_null())
            .exec(&*tx)
            .await
            .map_err(|e| e.to_string())?;
        tx.commit().await.map_err(|e| e.to_string())
    }

    // The welcome and invitation e-mails of the demo users are never sent: held, and then
    // deleted (also one a worker without the hold sent, so none of the demo stays)
    async fn delete_mail(&self) -> Fail<()> {
        if self.emails.is_empty() {
            return Ok(());
        }
        let tx = self.db.global().await.map_err(|e| e.to_string())?;
        email_outbox::Entity::delete_many()
            .filter(email_outbox::Column::ToEmail.is_in(self.emails.clone()))
            .exec(&*tx)
            .await
            .map_err(|e| e.to_string())?;
        tx.commit().await.map_err(|e| e.to_string())
    }

    // ---- moving an operation to its moment
    /// The instant before an operation: the rows created from it on are the operation's
    fn mark(&self) -> DateTime<Utc> {
        ids::now() - chrono::Duration::milliseconds(1)
    }

    /// Moves the dates of the rows created since (of these tables, or all) to when
    async fn moved(
        &self,
        since: DateTime<Utc>,
        when: DateTime<Utc>,
        tables: Option<&[&str]>,
    ) -> Fail<()> {
        let shift = ids::now() - when;
        if shift < chrono::Duration::minutes(1) {
            return Ok(());
        }
        let days = (self.today - ids::local(when).date()).num_days() as i32;
        let seconds = shift.num_microseconds().unwrap_or(i64::MAX) as f64 / 1e6;
        let tx = self
            .db
            .begin(&self.tenant)
            .await
            .map_err(|e| e.to_string())?;
        for table in tables.unwrap_or(DATED) {
            shift_table(&tx, table, since, seconds, days)
                .await
                .map_err(|e| format!("Moving {table}: {e}"))?;
        }
        tx.commit().await.map_err(|e| e.to_string())
    }

    fn day(&self, day: i64) -> NaiveDate {
        self.today + chrono::Duration::days(day)
    }

    // A moment of a day of the past (0 = today), in the time zone of the company
    fn moment(&mut self, day: i64, hour: u32, minute: u32) -> DateTime<Utc> {
        let second = self.random.random_range(0..60);
        let local = self
            .day(day)
            .and_hms_opt(hour, minute, second)
            .unwrap_or_default();
        local.and_utc() + chrono::Duration::hours(3)
    }

    // ---- HTTP
    async fn get(&mut self, path: &str) -> Fail<Value> {
        self.send(Method::GET, path, None, Some("owner"), 200).await
    }

    async fn post(&mut self, path: &str, body: &Value) -> Fail<Value> {
        self.send(Method::POST, path, Some(body), Some("owner"), 201)
            .await
    }

    async fn post_ok(&mut self, path: &str, body: &Value) -> Fail<Value> {
        self.send(Method::POST, path, Some(body), Some("owner"), 200)
            .await
    }

    async fn request(
        &self,
        method: Method,
        path: &str,
        body: Option<&Value>,
        user: Option<&str>,
    ) -> Fail<(u16, String)> {
        let mut request = self
            .http
            .request(method.clone(), format!("{}{path}", self.base))
            .header("accept", "application/json");
        if let Some(user) = user.and_then(|role| self.users.get(role)) {
            request = request.bearer_auth(&user.token);
        }
        if let Some(body) = body {
            request = request
                .header("content-type", "application/json")
                .body(body.to_string());
        }
        let response = request
            .send()
            .await
            .map_err(|e| format!("{method} {path}: {e}"))?;
        let status = response.status().as_u16();
        Ok((status, response.text().await.unwrap_or_default()))
    }

    async fn send(
        &mut self,
        method: Method,
        path: &str,
        body: Option<&Value>,
        user: Option<&str>,
        expected: u16,
    ) -> Fail<Value> {
        let (mut status, mut text) = self.request(method.clone(), path, body, user).await?;
        // The access token lasts 15 minutes: sign in again once
        if status == 401
            && let Some(role) = user
        {
            let current = self.users[role].clone();
            let signin = json!({"email": current.email, "password": self.password});
            let signed = self
                .request(Method::POST, "/v1/auth/signin", Some(&signin), None)
                .await?;
            let signed = expect(&Method::POST, "/v1/auth/signin", 200, signed.0, &signed.1)?;
            let token = s(&signed, "accessToken")?;
            if let Some(user) = self.users.get_mut(role) {
                user.token = token;
            }
            (status, text) = self.request(method.clone(), path, body, user).await?;
        }
        expect(&method, path, expected, status, &text)
    }

    async fn invitation_token(&self, email: &str) -> Fail<String> {
        let link = email_outbox::Entity::find()
            .filter(email_outbox::Column::ToEmail.eq(email))
            .filter(email_outbox::Column::Template.eq("invite"))
            .order_by_desc(email_outbox::Column::CreatedAt)
            .one(&*self.db.global().await.map_err(|e| e.to_string())?)
            .await
            .map_err(|e| e.to_string())?
            .and_then(|row| row.payload["link"].as_str().map(str::to_string));
        let link = link.ok_or_else(|| format!("No invitation e-mail to {email}"))?;
        link.split_once("token=")
            .map(|(_, token)| token.to_string())
            .ok_or_else(|| format!("No token in the invitation to {email}"))
    }

    async fn financial_category(&mut self, code: &str) -> Fail<String> {
        let found = self
            .get(&format!("/v1/financial-categories?code={code}"))
            .await?;
        s(&found, "[0].id")
    }

    // ---- values
    fn available(&self, warehouse: &str, product: &str) -> Decimal {
        self.stock
            .get(&(warehouse.to_string(), product.to_string()))
            .copied()
            .unwrap_or_default()
    }

    fn count(&mut self, name: &str, value: i64) {
        *self.counts.entry(name.to_string()).or_default() += value;
    }

    fn pick<T: Clone>(&mut self, list: &[T]) -> T {
        list[self.random.random_range(0..list.len())].clone()
    }

    // count of the list, in a random order
    fn distinct<T>(&mut self, list: Vec<T>, count: usize) -> Vec<T> {
        let mut keyed: Vec<(u32, T)> = list
            .into_iter()
            .map(|item| (self.random.random::<u32>(), item))
            .collect();
        keyed.sort_by_key(|(key, _)| *key);
        keyed
            .into_iter()
            .take(count)
            .map(|(_, item)| item)
            .collect()
    }

    // base + a random part of spread
    fn factor(&mut self, base: f64, spread: f64) -> Decimal {
        Decimal::from_f64(base + self.random.random::<f64>() * spread).unwrap_or(Decimal::ONE)
    }

    fn random_text(&mut self, length: usize, alphabet: &str) -> String {
        let alphabet: Vec<char> = alphabet.chars().collect();
        (0..length)
            .map(|_| alphabet[self.random.random_range(0..alphabet.len())])
            .collect()
    }

    fn log(&self, line: &str) {
        if self.verbose {
            println!("{line}");
        }
    }
}

fn expect(method: &Method, path: &str, expected: u16, status: u16, text: &str) -> Fail<Value> {
    if status != expected {
        return Err(format!(
            "{method} {path}: expected {expected}, got {status} {text}"
        ));
    }
    if text.is_empty() {
        return Ok(json!({}));
    }
    serde_json::from_str(text).map_err(|e| format!("{method} {path}: {e}"))
}

/// The text at the path (a.b[0].c); fails when missing
fn s(node: &Value, path: &str) -> Fail<String> {
    let mut node = Some(node);
    for part in path.split('.') {
        let (name, index) = match part.strip_suffix(']').and_then(|p| p.split_once('[')) {
            Some((name, index)) => (name, index.parse::<usize>().ok()),
            None => (part, None),
        };
        if !name.is_empty() {
            node = node.and_then(|n| n.get(name));
        }
        if let Some(index) = index {
            node = node.and_then(|n| n.get(index));
        }
    }
    match node {
        Some(Value::String(text)) => Ok(text.clone()),
        Some(Value::Number(number)) => Ok(number.to_string()),
        Some(Value::Bool(flag)) => Ok(flag.to_string()),
        _ => Err(format!("No {path}")),
    }
}

fn list(node: &Value) -> &[Value] {
    node.as_array().map(Vec::as_slice).unwrap_or_default()
}

// Not from the seeded random: the same --seed must not give the same password
fn random_password() -> String {
    const ALPHABET: &[u8] = b"abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    let mut bytes = [0u8; 14];
    rand::fill(&mut bytes);
    let middle: String = bytes
        .iter()
        .map(|b| char::from(ALPHABET[usize::from(*b) % ALPHABET.len()]))
        .collect();
    format!("Demo-{middle}7")
}

fn dec(text: &str) -> Decimal {
    text.parse().unwrap_or_default()
}

// Two decimals; above 50, the price ends in ,90
fn round(value: Decimal) -> Decimal {
    let value = value.round_dp_with_strategy(2, RoundingStrategy::MidpointAwayFromZero);
    if value > Decimal::from(50) {
        value.floor() + Decimal::new(90, 2)
    } else {
        value
    }
}

fn money(value: Decimal) -> String {
    let mut value = value.round_dp_with_strategy(2, RoundingStrategy::MidpointAwayFromZero);
    value.rescale(2);
    value.to_string()
}

fn slug(text: &str) -> String {
    let plain: String = text
        .chars()
        .map(|c| match c {
            'á' | 'à' | 'â' | 'ã' | 'ä' | 'Á' | 'À' | 'Â' | 'Ã' => 'a',
            'é' | 'ê' | 'É' | 'Ê' => 'e',
            'í' | 'Í' => 'i',
            'ó' | 'ô' | 'õ' | 'Ó' | 'Ô' | 'Õ' => 'o',
            'ú' | 'ü' | 'Ú' => 'u',
            'ç' | 'Ç' => 'c',
            other => other,
        })
        .filter(|c| c.is_ascii_alphanumeric() || *c == ' ')
        .collect();
    plain
        .to_lowercase()
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(".")
}

/// The check digits of a CNPJ base of 12 characters (alphanumeric: each one is worth its
/// ASCII code − 48)
pub fn cnpj(base12: &str) -> String {
    let mut value = base12.to_uppercase();
    for _ in 0..2 {
        let mut weight = value.len() as i64 - 7;
        let mut total = 0i64;
        for c in value.bytes() {
            total += (i64::from(c) - 48) * weight;
            weight = if weight == 2 { 9 } else { weight - 1 };
        }
        let rest = total % 11;
        value.push_str(&if rest < 2 { 0 } else { 11 - rest }.to_string());
    }
    value
}

/// A GTIN-13 of restricted circulation (prefix 2): never a real product's
fn gtin(first12: &str) -> String {
    let sum: u32 = first12
        .bytes()
        .enumerate()
        .map(|(i, c)| u32::from(c - b'0') * if i % 2 == 0 { 1 } else { 3 })
        .sum();
    format!("{first12}{}", (10 - sum % 10) % 10)
}

// The letters of the category initials, 5×7
fn glyph(letter: char) -> [u8; 7] {
    match letter {
        'A' | 'Á' => [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'C' => [0x0F, 0x10, 0x10, 0x10, 0x10, 0x10, 0x0F],
        'F' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        'I' => [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        'O' => [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'P' => [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        'R' => [0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'T' => [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        'V' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04],
        _ => [0x1F; 7],
    }
}

/// A square of the color with the white initials of the name (of its words of 3 letters
/// or more), as PNG
fn category_png(name: &str, color: &str) -> Fail<Vec<u8>> {
    const SIZE: u32 = 480;
    const DOT: u32 = 24;
    let hex = |at: usize| u8::from_str_radix(&color[at..at + 2], 16).unwrap_or(0);
    let mut image = image::RgbImage::from_pixel(SIZE, SIZE, image::Rgb([hex(1), hex(3), hex(5)]));
    let initials: Vec<char> = name
        .split(' ')
        .filter(|w| w.chars().count() > 2)
        .take(2)
        .filter_map(|w| w.chars().next())
        .flat_map(char::to_uppercase)
        .collect();
    let width = initials.len() as u32 * 6 * DOT - DOT;
    let (left, top) = ((SIZE - width) / 2, (SIZE - 7 * DOT) / 2);
    for (n, letter) in initials.into_iter().enumerate() {
        for (row, bits) in glyph(letter).into_iter().enumerate() {
            for column in 0..5u32 {
                if bits & (0x10 >> column) == 0 {
                    continue;
                }
                let x = left + (n as u32 * 6 + column) * DOT;
                let y = top + row as u32 * DOT;
                for dy in 0..DOT {
                    for dx in 0..DOT {
                        image.put_pixel(x + dx, y + dy, image::Rgb([255, 255, 255]));
                    }
                }
            }
        }
    }
    let mut png = std::io::Cursor::new(Vec::new());
    image
        .write_to(&mut png, image::ImageFormat::Png)
        .map_err(|e| e.to_string())?;
    Ok(png.into_inner())
}

/// seed-demo [options]: runs the seed against this process, listening on the loopback only
/// and without the jobs, and prints the users once
pub async fn command(args: &[String]) -> Fail<()> {
    let options = Options::parse(args)?;
    let settings = Settings::from(|name| match name {
        "JOBS_ENABLED" => Some("false".into()),
        _ => std::env::var(name).ok(),
    })?;
    let db = crate::connect(&settings).await?;
    if settings.migrate_at_start {
        crate::migrate(&db).await?;
    }
    let state = crate::build_state(settings, db.clone())?;
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0")
        .await
        .map_err(|e| format!("Listen: {e}"))?;
    let base = format!(
        "http://{}",
        listener.local_addr().map_err(|e| e.to_string())?
    );
    let app = crate::app(state).into_make_service_with_connect_info::<SocketAddr>();
    tokio::spawn(async move { axum::serve(listener, app).await.ok() });
    mail::HELD.store(true, Ordering::Relaxed);
    let started = std::time::Instant::now();
    let outcome = run(&base, db, options, true).await?;
    println!();
    println!(
        "Demo company {} ({}) in {}s",
        outcome.company_id,
        outcome.trade_name,
        started.elapsed().as_secs()
    );
    for (name, count) in &outcome.counts {
        println!("  {name}: {count}");
    }
    println!();
    println!("Users (the password is shown only now):");
    for user in &outcome.users {
        println!("  {:<13} {}", user.role, user.email);
    }
    println!("  {:<13} {}", "password", outcome.password);
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_check_digits_are_the_ones_of_the_cnpj() {
        assert_eq!(cnpj("123456780001"), "12345678000195");
        assert!(documents::is_valid_cnpj(&cnpj("DEMO12340001")));
        assert!(documents::is_valid_gtin(&gtin("200000000001")));
        assert_eq!(slug("Clínica Bem Estar"), "clinica.bem.estar");
        assert_eq!(round(dec("123.456")), dec("123.90"));
        assert_eq!(money(dec("7")), "7.00");
    }

    #[test]
    fn the_options_are_read() {
        let args: Vec<String> = ["--cnpj", "X", "--seed", "7", "--no-images"]
            .map(String::from)
            .to_vec();
        let options = Options::parse(&args).expect("the options");
        assert_eq!(options.cnpj.as_deref(), Some("X"));
        assert_eq!(options.seed, 7);
        assert!(!options.images);
        assert!(Options::parse(&["--what".to_string()]).is_err());
    }

    #[test]
    fn the_category_image_is_a_png() {
        let png = category_png("Áudio e vídeo", "#fdd835").expect("the image");
        assert!(png.starts_with(b"\x89PNG"));
    }
}

/// Moves back the dated columns of the rows of E created since: the instants by the seconds,
/// the dates by the days (an entity without created_at is left as it is)
async fn shift<E: EntityTrait>(
    tx: &DatabaseTransaction,
    since: DateTime<Utc>,
    seconds: f64,
    days: i32,
) -> Result<(), DbErr> {
    let Ok(created) = E::Column::from_str("created_at") else {
        return Ok(());
    };
    let interval = || {
        let mut args = vec![Expr::val(0); 6];
        args.push(Expr::val(seconds));
        Func::cust("make_interval").args(args)
    };
    let mut update = E::update_many();
    let mut any = false;
    for column in E::Column::iter() {
        let moved = match column.def().get_column_type() {
            ColumnType::Date => Expr::col(column).sub(days),
            ColumnType::TimestampWithTimeZone => Expr::col(column).sub(interval()),
            _ => continue,
        };
        update = update.col_expr(column, moved);
        any = true;
    }
    if any {
        update.filter(created.gte(since)).exec(tx).await?;
    }
    Ok(())
}

// The tables of a company whose rows the demo moves to their moment (not the history)
macro_rules! dated_tables {
    ($($table:ident),+ $(,)?) => {
        const DATED: &[&str] = &[$(stringify!($table)),+];

        async fn shift_table(
            tx: &DatabaseTransaction,
            table: &str,
            since: DateTime<Utc>,
            seconds: f64,
            days: i32,
        ) -> Result<(), DbErr> {
            match table {
                $(stringify!($table) => shift::<tables::$table::Entity>(tx, since, seconds, days).await,)+
                _ => Ok(()),
            }
        }
    };
}

dated_tables!(
    brand,
    brand_model,
    cash_session,
    color,
    cost_center,
    document_sequence,
    financial_account,
    financial_category,
    financial_installment,
    financial_title,
    financial_transaction,
    financial_transfer,
    inventory_count,
    inventory_count_item,
    membership,
    membership_role,
    membership_store,
    partner,
    partner_address,
    partner_contact,
    payment_method,
    payment_term,
    product,
    product_category,
    product_image,
    purchase_order,
    purchase_order_item,
    purchase_receipt,
    purchase_receipt_item,
    role,
    sales_order,
    sales_order_item,
    sales_order_payment,
    service_order,
    service_order_equipment,
    service_order_item,
    service_order_status_history,
    stock_balance,
    stock_movement,
    stock_transfer,
    stock_transfer_item,
    store,
    unit,
    warehouse,
);
