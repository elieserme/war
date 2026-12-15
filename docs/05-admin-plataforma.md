# 05 — Admin: o painel da plataforma

## 1. Papel do admin

O admin é o painel de quem **opera o SaaS**: os operadores do decisao.net e, a partir da P5, os
parceiros. Ele não repete o frontend: as telas de uma empresa (cadastro, lojas, usuários, perfis,
configurações) ficam no frontend (06), e o dono as usa lá. O admin vê **todas** as empresas e contas,
bloqueia e desbloqueia, mantém os planos, a assinatura e as faturas de cada empresa, administra os
operadores e mostra a auditoria. Os parceiros, com o seu portal, entraram na fase P5 (10 §3.5.1); o painel e os relatórios com CSV, na P6 (10 §4.2.1).

## 2. Acesso

- Contas próprias (`platform_account`), separadas dos usuários das empresas, nas rotas
  `/v1/platform/*` (04 §14, 10 §3.1). Um token de empresa não entra nelas, nem o contrário.
- Login em dois passos: e-mail e senha (`POST /platform/auth/signin`), depois o código de 6 dígitos do
  app autenticador (`POST /platform/auth/verify`). Na primeira entrada a conta ainda não tem o segundo
  fator: a tela mostra o QR code (`otpauth://`, gerado no navegador com `qrcode`) e a chave para
  digitar, e o código confirma que o app a guardou.
- O primeiro operador é criado pela linha de comando, com a senha de `PLATFORM_OPERATOR_PASSWORD` (que
  segue a política de senhas) ou uma gerada e mostrada uma vez; os demais, por um operador, na tela
  Operadores:
  - em desenvolvimento, em `api/`: `go run ./cmd/decisao platform-operator --email ... --name ...`;
  - em produção (a imagem não tem Go; o binário `decisao` é o entrypoint), na pasta do
    `docker-compose.prod.yml` e do `.env`, com a imagem atual (`pull api`):

    ```sh
    docker compose -f docker-compose.prod.yml run --rm -e PLATFORM_OPERATOR_PASSWORD='...' api       platform-operator --email voce@exemplo.com --name "Seu Nome"
    ```

    `run --rm` sobe um contêiner avulso com o mesmo banco e as mesmas variáveis, sem mexer na API no ar;
    a resposta é `Operator <e-mail> (<id>) created.`
- Para entrar: abrir o admin (`ADMIN_URL`), e-mail e senha; na primeira vez, ler o QR code com o app
  autenticador (Google Authenticator, Microsoft Authenticator, 1Password, Authy…) e digitar o código; nas
  seguintes, o código do app a cada entrada.
- Tokens no `localStorage` (`platformAccessToken`, `platformRefreshToken`); um 401 renova uma vez
  (o refresh gira a cada uso) e, se não der, volta ao login. A sessão dura no máximo 12 horas.

## 3. Stack

| Item | Escolha |
|------|---------|
| UI | React 18, Material UI 6, MUI X Data Grid 7 (listas paginadas no servidor) |
| Rotas | React Router 6 |
| QR code | `qrcode` |
| Build | Vite 7, TypeScript 5.9 |

Sem refine: as telas são poucas e específicas, e o refine servia ao CRUD das telas de empresa, que
foram para o frontend (P1).

## 4. Estrutura

```
admin/src/
  api.ts                cliente de /v1/platform: tokens, refresh, request(), page()
  auth.tsx              conta logada (GET /platform/auth/me), signedIn, signOut
  useLoad.ts            carga com recarga
  format.ts             datas, CNPJ, dinheiro, papéis, situações da assinatura e ações da auditoria em pt-BR
  theme.ts              tema claro/escuro do MUI
  components/
    Layout.tsx          menu lateral, cabeçalho com a conta, PageHeader
    common.tsx          StatusChip, Field, Section, ConfirmDialog (com motivo), useToast
    FormDialog.tsx      diálogo de alguns campos (valor, data, motivo) das ações de cobrança
  pages/
    Login.tsx           senha, depois o código (setup com QR na primeira vez)
    Companies.tsx       lista e detalhe da empresa, bloquear/desbloquear
    SubscriptionSection.tsx  a assinatura no detalhe da empresa: trocar plano, prorrogar teste
    Plans.tsx           planos: lista, novo e editar
    Invoices.tsx        faturas: lista, detalhe (reembolsar, baixa manual, novo vencimento), InvoiceTable
    Users.tsx           lista e detalhe da conta, bloquear/desbloquear, encerrar sessões
    Operators.tsx       contas da plataforma: criar, bloquear, remover o segundo fator
    Audit.tsx           auditoria com filtro por operador e por alvo
    MyAccount.tsx       dados da conta e troca de senha
```

## 5. Telas

| Tela | O que faz |
|------|-----------|
| Empresas | Lista paginada (mais novas primeiro), busca por nome, razão social, CNPJ ou e-mail e filtros de situação e de assinatura; colunas: empresa, CNPJ, dono, plano, assinatura, usuários ativos, situação, último acesso, criação |
| Empresa | Dados, lojas, assinatura (plano, situação, fim do teste, uso × limites, troca agendada; **Trocar plano** na hora, **Prorrogar teste**, **Desconto** e **Crédito**), faturas (as 12 últimas, com o detalhe), usuários (com papéis e situação no vínculo); **Bloquear** pede o motivo, que aparece na faixa da empresa bloqueada; **Desbloquear** |
| Suporte | Os chamados de todas as empresas, os abertos primeiro pela última atividade; busca por assunto, empresa, CNPJ ou número e filtros de situação ("Aguardando o suporte", "Aguardando o cliente", "Encerrado") e categoria. O chamado é a conversa (o suporte à direita), com imagens em miniatura e PDFs para baixar; **Responder** com até 5 arquivos (reabre um encerrado) e **Encerrar**. **Abrir chamado** escolhe a empresa e um usuário dela; a tela da empresa também tem **Abrir chamado** e **Chamados** |
| Faturas | Todas as faturas, busca por empresa, CNPJ ou número e filtro de situação (com "Vencida"); o detalhe mostra valores, pagamento e reembolsos, com **Reembolsar** (total ou parcial, pelo Mercado Pago quando pago lá), **Baixa manual** (com nota) e **Novo vencimento**; a NFS-e da fatura (abre o detalhe dela) e **Emitir NFS-e** numa paga sem nota viva |
| Fiscal | O emitente da NFS-e das mensalidades, a decisao.net (11 §8): o que falta para emitir, dados e endereço, a NFS-e (ligada, ambiente com a confirmação ao passar a produção, código nacional, alíquota, descrição), o certificado A1 (enviar com a senha, validade, trocar, remover) e as NFS-e emitidas (filtro de situação; o detalhe com as mensagens da prefeitura, PDF, XML, **Consultar** e **Cancelar a NFS-e** com o motivo) |
| Planos | Preço, limites de usuários e lojas, empresas em cada plano, ativo, privado, padrão (estrela); **Novo plano** e editar no mesmo diálogo |
| Contas de usuário | Usuários de todas as empresas, busca por nome ou e-mail, "só as bloqueadas" |
| Conta | Dados, sessões abertas, verificação em duas etapas, empresas; **Bloquear** (com motivo), **Desbloquear**, **Encerrar sessões**, **Desativar 2 etapas** (com motivo, numa emergência: a pessoa perdeu o celular e os códigos), **Desativar login social** e **Reativar login social** (com motivo, a pedido da pessoa; mostra as contas Google e Apple vinculadas e quem desativou, 02 §5.7) |
| Operadores | Contas da plataforma com situação e segundo fator; **Novo operador** (nome, e-mail, senha inicial); bloquear (nunca a própria conta nem o último operador ativo), desbloquear, remover o segundo fator |
| Auditoria | Cada ação: quando, quem, o quê, alvo (com link para empresa e conta), detalhes (o motivo do bloqueio) e IP |
| Minha conta | Dados e troca de senha (as outras sessões acabam) |

## 6. Configuração

- `VITE_API_URL`: a API (ex.: `https://api.decisao.net/v1`); sem ela, `/api/v1`, que o Vite encaminha
  para `API_TARGET` (padrão `http://localhost:8080`) em desenvolvimento.
- O tema (claro, escuro ou o do sistema) fica no `localStorage` (`decisao-admin-mode`), lido também
  pelo `index.html` para não piscar.
