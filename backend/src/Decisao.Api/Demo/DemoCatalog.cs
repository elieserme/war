namespace Decisao.Api.Demo;

/// <summary>The fictitious catalog, services and equipment of the demonstration company</summary>
internal static class DemoCatalog
{
    /// <summary>A category, the products of it (name, cost) and the color of its image</summary>
    public sealed record Line(string Category, string Color, (string Name, string Cost)[] Items);

    public static readonly Line[] Lines =
    [
        new("Celulares", "#1e88e5", [("Smartphone 128 GB", "899"), ("Smartphone 256 GB", "1290"), ("Smartphone 64 GB", "589"), ("Smartphone Pro 256 GB", "2390")]),
        new("Capas e películas", "#8e24aa", [("Capa anti-impacto", "9.9"), ("Capa de silicone", "6.5"), ("Película de vidro 3D", "4.2"), ("Película de privacidade", "8.9"), ("Capa carteira", "14")]),
        new("Carregadores e cabos", "#fb8c00", [("Carregador USB-C 20 W", "24"), ("Carregador turbo 33 W", "39"), ("Cabo USB-C 1 m", "8.5"), ("Cabo Lightning 1 m", "11"), ("Carregador veicular", "17")]),
        new("Fones de ouvido", "#43a047", [("Fone Bluetooth TWS", "49"), ("Fone com fio P2", "12"), ("Headset gamer", "89"), ("Fone esportivo", "35")]),
        new("Informática", "#3949ab", [("Notebook 15,6\" 8 GB", "2190"), ("Notebook 14\" 16 GB", "3290"), ("Monitor 24\" Full HD", "589"), ("Mini PC", "1190")]),
        new("Periféricos", "#00897b", [("Mouse sem fio", "29"), ("Teclado USB", "32"), ("Kit teclado e mouse", "59"), ("Webcam Full HD", "99"), ("Mouse gamer", "69")]),
        new("Armazenamento", "#6d4c41", [("Pendrive 64 GB", "19"), ("Cartão microSD 128 GB", "39"), ("SSD 480 GB", "149"), ("HD externo 1 TB", "259")]),
        new("Redes", "#546e7a", [("Roteador Wi-Fi 6", "219"), ("Repetidor Wi-Fi", "79"), ("Cabo de rede 5 m", "12"), ("Switch 8 portas", "99")]),
        new("Peças para celular", "#e53935", [("Tela para smartphone", "120"), ("Bateria para smartphone", "45"), ("Conector de carga", "15"), ("Alto-falante", "18")]),
        new("Peças para notebook", "#d81b60", [("Teclado para notebook", "95"), ("Bateria para notebook", "160"), ("Memória RAM 8 GB", "119"), ("Cooler para notebook", "39")]),
        new("Áudio e vídeo", "#fdd835", [("Caixa de som Bluetooth", "89"), ("Smart TV box", "159"), ("Cabo HDMI 2 m", "14"), ("Soundbar", "329")]),
    ];

    public static readonly string[] Brands = ["Nexa", "Volt", "Áurea", "Kyra", "Orbix", "Lumen"];

    public static readonly (string Name, string Price, string Unit)[] Services =
    [
        ("Troca de tela de smartphone", "120", "UN"), ("Troca de bateria de smartphone", "80", "UN"),
        ("Troca de conector de carga", "90", "UN"), ("Formatação com backup", "150", "UN"),
        ("Limpeza interna de notebook", "130", "UN"), ("Troca de teclado de notebook", "100", "UN"),
        ("Instalação de SSD e sistema", "120", "UN"), ("Diagnóstico técnico", "60", "UN"),
        ("Remoção de vírus", "90", "UN"), ("Configuração de rede Wi-Fi", "110", "UN"),
        ("Recuperação de dados", "350", "UN"), ("Atualização de software", "50", "UN"),
        ("Troca de pasta térmica", "70", "UN"), ("Reparo em placa", "250", "UN"),
        ("Instalação de programas", "60", "UN"), ("Hora técnica em campo", "120", "HR"),
        ("Hora técnica remota", "90", "HR"), ("Banho químico", "140", "UN"),
        ("Troca de alto-falante", "70", "UN"), ("Montagem de computador", "180", "UN"),
    ];

    public static readonly (string Kind, string Model, string Issue, string PartCategory)[] Equipments =
    [
        ("Celular", "Smartphone Kyra K5", "Tela trincada após queda", "Peças para celular"),
        ("Celular", "Smartphone Orbix X2", "Bateria descarrega rápido", "Peças para celular"),
        ("Celular", "Smartphone Nexa N10", "Não carrega", "Peças para celular"),
        ("Notebook", "Notebook Lumen L14", "Superaquecendo e desligando", "Peças para notebook"),
        ("Notebook", "Notebook Volt V15", "Teclado com teclas falhando", "Peças para notebook"),
        ("Notebook", "Notebook Áurea A3", "Muito lento", "Peças para notebook"),
        ("Tablet", "Tablet Nexa T8", "Não liga", "Peças para celular"),
    ];

    public static readonly string[] FirstNames =
    [
        "Ana", "Carlos", "Mariana", "João", "Fernanda", "Lucas", "Beatriz", "Pedro", "Camila", "Rafael", "Larissa", "Gustavo",
        "Aline", "Thiago", "Vanessa", "Rodrigo", "Priscila", "Felipe", "Tatiane", "André", "Renata", "Eduardo", "Simone", "Leandro",
    ];

    public static readonly string[] LastNames =
        ["Souza", "Oliveira", "Santos", "Almeida", "Ferreira", "Ribeiro", "Gomes", "Barbosa", "Araújo", "Cardoso", "Teixeira", "Mendes"];

    public static readonly string[] Streets =
    [
        "Rua Augusta", "Rua da Consolação", "Rua Vergueiro", "Avenida Brigadeiro Luís Antônio", "Rua Teodoro Sampaio",
        "Rua Domingos de Morais", "Avenida Rebouças", "Rua Haddock Lobo",
    ];

    public static readonly string[] CompanyCustomers = ["Clínica Bem Estar", "Escritório Contábil Prisma", "Escola Nova Geração", "Imobiliária Horizonte"];

    public static readonly string[] Suppliers =
    [
        "Distribuidora Conecta", "Atacado Mobile Center", "TecnoParts Importação", "Info Supply Distribuidora",
        "Acessórios Brasil Atacado", "Rede & Cabos Distribuidora", "Som e Imagem Atacadista", "Peças Express",
    ];

    /// <summary>The people invited, by role</summary>
    public static readonly (string Role, string Name)[] Team =
    [
        ("admin", "Rafael Moreira"), ("manager", "Patrícia Lima"), ("seller", "Bruno Carvalho"),
        ("technician", "Diego Martins"), ("stock_keeper", "Marcos Pereira"), ("finance", "Juliana Rocha"),
    ];

    /// <summary>The monthly bills: category code, description, amount (0: varies) and due day</summary>
    public static readonly (string Code, string Description, decimal Amount, int DueDay)[] Bills =
    [
        ("2.05", "Aluguel da loja", 4800m, 10), ("2.06", "Energia elétrica", 0m, 15), ("2.08", "Internet e telefone", 249.90m, 20),
        ("2.03", "Folha de pagamento", 14200m, 5), ("2.09", "Impostos (DAS)", 0m, 20),
    ];
}
