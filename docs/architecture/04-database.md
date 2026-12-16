# Banco de dados e Code First

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](05-multitenancy.md)

## Estrutura de destino

Um banco compartilhado, um `AppDbContext` inicial, configurações Fluent API por entidade e uma sequência de migrations. O [modelo atual](../03-modelo-de-dados.md) usa tabelas em `public` e documento textual como identificador da empresa. O novo banco começa vazio em ambiente separado.

| Schemas | Conteúdo |
|---|---|
| `saas`, `identity`, `organization` | Contrato, usuários, vínculos, empresas e estabelecimentos |
| `catalog`, `pricing`, `inventory` | Cadastros, preços, lotes, reservas e saldos |
| `purchasing`, `sales`, `service`, `pos` | Documentos comerciais, atendimento e caixa |
| `finance`, `ledger` | Títulos, liquidações e partidas |
| `tax`, `fiscal`, `reference` | Regras, documentos e referências comuns |
| `sync`, `audit`, `infra` | Alterações, revisões, inbox e outbox |
| `reporting`, `analytics` | Definições de relatórios e agregados reconstruíveis |

## Identidade e precisão

UUID v7 para novos identificadores de negócio. Preservar geração monotônica por processo quando necessária. Não há ordenação global entre aparelhos. Usar posição explícita nos itens. CPF e CNPJ são texto normalizado, com letras preservadas e validação do documento aplicável.

| Valor | Proposta inicial |
|---|---|
| Totais em reais | `numeric(18,2)` |
| Preço, custo e quantidade | `numeric(18,6)` |
| Fator de conversão | `numeric(24,12)` |
| Percentual | `numeric(9,6)` |
| Instante, data, hora | `timestamptz`, `date`, `time` |

A precisão do leiaute fiscal prevalece nas informações de emissão. Conferir a amplitude dos cálculos intermediários e os limites no mobile.

## Migrations e aceite

Recuperar configurações históricas e comparar extensão por extensão, incluindo busca textual, índices, restrições e SQL inicial. Introduzir RLS e permissões com SQL versionado na migration. Gerar e revisar o script antes do deploy por processo único. Proibir dois migradores sobre o mesmo banco.

Validar criação do zero, atualização de uma versão anterior de teste e restauração. O pipeline deve inventariar cada tabela como global, compartilhada ou segregada e verificar a presença das restrições declaradas em [Multiempresa](05-multitenancy.md).
