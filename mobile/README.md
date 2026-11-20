# decisao.net — app mobile

O app Expo (React Native) da decisao.net, para o balcão e o campo: consulta de estoque, venda
rápida e ordens de serviço. Fala só com a API Go (`../api`). O plano está em
[`../docs/07-mobile-expo.md`](../docs/07-mobile-expo.md) e as fases em
[`../docs/08-roadmap-e-aceite.md`](../docs/08-roadmap-e-aceite.md) (F9).

Feito a partir do template Soft UI Pro React Native (`../examples/mobile`, somente leitura), cujo
README documenta as propriedades dos componentes (`Block`, `Text`, `Button`, `Input`...).

## Rodar

Node 22 (`.nvmrc`), e então:

```sh
npm install
cp .env.example .env.local    # a API da máquina, pelo IP dela na rede
npm start                      # Expo: um development build (expo-dev-client) ou um simulador
```

## Conferir

```sh
npm run typecheck
npm run lint
npm test
npx expo-doctor
```

## Tipos da API

`src/api/openapi.ts` é gerado do documento OpenAPI da API, o mesmo arquivo do web:
`npm run gen:api` (precisa do Go). A CI falha se ele for diferente de `frontend/src/api/openapi.ts`.
