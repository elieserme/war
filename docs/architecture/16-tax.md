# Determinação tributária e vigência

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](17-fiscal.md)

## Escopo e fronteiras

Primeira etapa para MEI (CRT 4) e Simples Nacional (CRT 1). Planejar excesso de sublimite (CRT 2) e regime normal (CRT 3) em fases seguintes. Classificar Lucro Presumido e Real separadamente quando aplicável. O regime de apuração de IBS/CBS tem campo e vigência próprios. Cobertura de um regime não significa homologação de todas as operações.

## Contrato do cálculo

| Entrada | Conteúdo |
|---|---|
| Emitente | Empresa, estabelecimento, UF e enquadramentos vigentes |
| Operação | Natureza, finalidade, datas relevantes, destino e características do destinatário |
| Item | Variação ou serviço, classificações, origem, quantidade, unidade e valores discriminados |
| Política | Perfil, versão, base normativa, intervalos, exceções e arredondamento |

Resolver a data aplicável por regra. Intervalos de vigência propostos incluem o início e excluem o fim. Publicar nova versão sem alterar cálculos emitidos. Se houver empate de regras aplicáveis, classificação incompleta ou cenário não coberto, devolver pendência identificando o item e o dado necessário.

Manter em C# algoritmos determinísticos. Em `tax.rule_version` armazenar parâmetros aprovados. Persistir em `tax.calculation_item` entrada relevante, regra, bases, deduções, alíquotas, resultados e versão do algoritmo. Calcular somente os grupos aplicáveis, incluindo tributos em transição quando exigidos.

## Homologação por cenário

Definir casos com o responsável fiscal por UF, atividade, competência, produto e operação. Comparar a memória de cálculo e o XML com valores esperados, incluindo descontos, frete e devoluções. Na virada de vigência, reproduzir o documento anterior e aplicar a regra nova apenas onde couber.

Consultar o [Portal da NF-e](https://www.nfe.fazenda.gov.br/portal/principal.aspx), o [Simples Nacional](https://www8.receita.fazenda.gov.br/SimplesNacional/) e a [documentação técnica da NFS-e](https://www.gov.br/nfse/pt-br/biblioteca/documentacao-tecnica/documentacao-atual/). Registrar nota técnica, versão de schema, data e evidência por caso aprovado. A especificação não fixa alíquotas nem substitui validação tributária.
