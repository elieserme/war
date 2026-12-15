import { useState, type FormEvent } from "react";
import { Link as RouterLink, useNavigate, useParams } from "react-router-dom";

import { AddOutlined, ArrowBack, ContentCopyOutlined, EditOutlined, PaymentsOutlined, SearchOutlined } from "@mui/icons-material";
import {
  Alert,
  Box,
  Button,
  Chip,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  FormControlLabel,
  IconButton,
  InputAdornment,
  LinearProgress,
  MenuItem,
  Switch,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  TablePagination,
  TextField,
  Tooltip,
} from "@mui/material";
import { type GridColDef, type GridPaginationModel } from "@mui/x-data-grid";

import { type Account, api } from "../api";
import { errorMessage, Field, FieldGrid, Section, StatusChip, useToast } from "../components/common";
import { FormDialog } from "../components/FormDialog";
import { PageHeader } from "../components/Layout";
import { ServerDataGrid } from "../components/ServerDataGrid";
import { formatCnpj, formatDate, formatDateTime, formatInteger, formatMoney } from "../format";
import { SubscriptionChip } from "./SubscriptionSection";
import { useDebounced, useLoad } from "../useLoad";

export interface Partner {
  id: string;
  kind: "consultant" | "accountant" | "other";
  name: string;
  document: string | null;
  email: string | null;
  phone: string | null;
  referralCode: string;
  commissionPercent: string;
  commissionMonths: number | null;
  pixKey: string | null;
  status: "active" | "inactive";
  notes: string | null;
  createdAt: string;
  companies: number;
  balance: string;
  earned: string;
}

interface PartnerDetail extends Partner {
  accounts: Account[];
}

interface PartnerCompany {
  id: string;
  cnpj: string;
  tradeName: string;
  status: string;
  plan: string;
  subscriptionStatus: string;
  partnerSince: string | null;
  createdAt: string | null;
  earned: string;
}

interface Commission {
  id: string;
  companyId: string;
  companyName: string;
  invoiceId: string;
  invoiceNumber: number;
  periodStart: string;
  base: string;
  percent: string;
  amount: string;
  payoutId: string | null;
  createdAt: string;
}

interface Payout {
  id: string;
  amount: string;
  paidAt: string;
  method: string;
  reference: string | null;
  createdAt: string;
  commissions: number;
  accountName: string | null;
}

export const KIND_LABEL: Record<Partner["kind"], string> = { consultant: "Consultor", accountant: "Contador", other: "Outro" };

/** The signup of the ERP with the partner's code: the referral link (10 §3.5). */
const APP_URL = (import.meta.env.VITE_APP_URL as string | undefined) ?? "https://app.decisao.net";
export const referralLink = (code: string) => `${APP_URL.replace(/\/$/, "")}/auth/signup?ref=${encodeURIComponent(code)}`;

const percentText = (partner: Partner) =>
  `${Number(partner.commissionPercent).toLocaleString("pt-BR")}%${partner.commissionMonths ? ` por ${partner.commissionMonths} meses` : ", sempre"}`;

const columns: GridColDef<Partner>[] = [
  { field: "name", headerName: "Parceiro", flex: 1.4, minWidth: 180, sortable: false },
  { field: "kind", headerName: "Tipo", width: 110, sortable: false, valueFormatter: (value: Partner["kind"]) => KIND_LABEL[value] },
  { field: "referralCode", headerName: "Código", width: 150, sortable: false },
  { field: "commissionPercent", headerName: "Comissão", width: 170, sortable: false, valueGetter: (_v, row) => percentText(row) },
  { field: "companies", headerName: "Empresas", width: 100, type: "number", sortable: false },
  { field: "balance", headerName: "A pagar", width: 120, sortable: false, valueFormatter: (value) => formatMoney(value) },
  { field: "status", headerName: "Situação", width: 110, sortable: false, renderCell: ({ value }) => <StatusChip status={value} /> },
];

/** The partners of the platform: who brings companies, with the balance to pay to each. */
export const PartnerList = () => {
  const navigate = useNavigate();
  const [q, setQ] = useState("");
  const debouncedQ = useDebounced(q);
  const [status, setStatus] = useState("");
  const [creating, setCreating] = useState(false);
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 25 });
  const { data, error, loading } = useLoad(
    (signal) => api.page<Partner>("/partners", { q: debouncedQ, status, page: paging.page, size: paging.pageSize }, signal),
    [debouncedQ, status, paging.page, paging.pageSize],
  );
  return (
    <>
      <PageHeader
        title="Parceiros"
        subtitle={data ? `${formatInteger(data.total)} parceiros` : " "}
        actions={
          <Button variant="contained" startIcon={<AddOutlined />} onClick={() => setCreating(true)}>
            Novo parceiro
          </Button>
        }
      />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap" }}>
        <TextField
          placeholder="Nome, código, e-mail ou documento"
          value={q}
          onChange={(e) => {
            setQ(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 300, flexGrow: { xs: 1, sm: 0 } }}
          slotProps={{ input: { startAdornment: <InputAdornment position="start"><SearchOutlined fontSize="small" /></InputAdornment> } }}
        />
        <TextField select label="Situação" value={status} onChange={(e) => setStatus(e.target.value)} sx={{ minWidth: 160 }}>
          <MenuItem value="">Todas</MenuItem>
          <MenuItem value="active">Ativos</MenuItem>
          <MenuItem value="inactive">Inativos</MenuItem>
        </TextField>
      </Box>
      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
      <ServerDataGrid
        rows={data?.items ?? []}
        columns={columns}
        total={data?.total ?? 0}
        loading={loading}
        paging={paging}
        onPagingChange={setPaging}
        onRowSelect={(row) => navigate(`/partners/${row.id}`)}
      />
      {creating && <PartnerDialog onClose={() => setCreating(false)} onSaved={(partner) => navigate(`/partners/${partner.id}`)} />}
    </>
  );
};

/** The register of a partner: new or changed. */
const PartnerDialog = ({ partner, onClose, onSaved }: { partner?: Partner; onClose: () => void; onSaved: (partner: Partner) => void }) => {
  const [values, setValues] = useState({
    name: partner?.name ?? "",
    kind: partner?.kind ?? "accountant",
    document: partner?.document ?? "",
    email: partner?.email ?? "",
    phone: partner?.phone ?? "",
    referralCode: partner?.referralCode ?? "",
    commissionPercent: partner ? String(Number(partner.commissionPercent)) : "",
    commissionMonths: partner?.commissionMonths ? String(partner.commissionMonths) : "",
    pixKey: partner?.pixKey ?? "",
    notes: partner?.notes ?? "",
    active: partner ? partner.status === "active" : true,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (name: keyof typeof values) => (e: { target: { value: string } }) => setValues((v) => ({ ...v, [name]: e.target.value }));
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    const body = {
      name: values.name.trim(),
      kind: values.kind,
      document: values.document.trim() || null,
      email: values.email.trim() || null,
      phone: values.phone.trim() || null,
      referralCode: values.referralCode.trim() || null,
      commissionPercent: values.commissionPercent.trim().replace(",", ".") || "0",
      commissionMonths: values.commissionMonths.trim() ? Number(values.commissionMonths) : null,
      pixKey: values.pixKey.trim() || null,
      notes: values.notes.trim() || null,
      status: values.active ? "active" : "inactive",
    };
    try {
      onSaved(partner ? await api.put<Partner>(`/partners/${partner.id}`, body) : await api.post<Partner>("/partners", body));
      onClose();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="sm">
      <form onSubmit={submit}>
        <DialogTitle>{partner ? "Editar parceiro" : "Novo parceiro"}</DialogTitle>
        <DialogContent>
          {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
          <Box sx={{ display: "grid", gridTemplateColumns: { xs: "1fr", sm: "1fr 1fr" }, gap: 2, mt: 1 }}>
            <TextField label="Nome" required autoFocus value={values.name} onChange={set("name")} sx={{ gridColumn: { sm: "span 2" } }} />
            <TextField select label="Tipo" value={values.kind} onChange={set("kind")}>
              {Object.entries(KIND_LABEL).map(([value, label]) => (
                <MenuItem key={value} value={value}>{label}</MenuItem>
              ))}
            </TextField>
            <TextField label="CPF ou CNPJ" value={values.document} onChange={set("document")} />
            <TextField label="E-mail" value={values.email} onChange={set("email")} inputMode="email" />
            <TextField label="Telefone" value={values.phone} onChange={set("phone")} inputMode="tel" />
            <TextField label="Código de indicação" value={values.referralCode} onChange={set("referralCode")} helperText={partner ? undefined : "Vazio: gerado do nome"} />
            <TextField label="Chave Pix" value={values.pixKey} onChange={set("pixKey")} />
            <TextField
              label="Comissão"
              value={values.commissionPercent}
              onChange={set("commissionPercent")}
              inputMode="decimal"
              slotProps={{ input: { endAdornment: <InputAdornment position="end">%</InputAdornment> } }}
              helperText="Sobre o valor pago de cada fatura"
            />
            <TextField label="Por quantos meses" value={values.commissionMonths} onChange={set("commissionMonths")} inputMode="numeric" helperText="Desde a ligação; vazio: sempre" />
            <TextField label="Observações" value={values.notes} onChange={set("notes")} multiline minRows={2} sx={{ gridColumn: { sm: "span 2" } }} helperText="Só os operadores veem" />
            <FormControlLabel control={<Switch checked={values.active} onChange={(e) => setValues((v) => ({ ...v, active: e.target.checked }))} />} label="Ativo: o código liga empresas e as faturas pagas geram comissão" sx={{ gridColumn: { sm: "span 2" } }} />
          </Box>
        </DialogContent>
        <DialogActions>
          <Button onClick={onClose} disabled={busy}>Cancelar</Button>
          <Button type="submit" variant="contained" disabled={busy || !values.name.trim()}>Salvar</Button>
        </DialogActions>
      </form>
    </Dialog>
  );
};

/** The referral code and its link, to copy. */
const ReferralLink = ({ code }: { code: string }) => {
  const { show, toast } = useToast();
  const link = referralLink(code);
  return (
    <Box sx={{ display: "flex", alignItems: "center", gap: 1, flexWrap: "wrap" }}>
      <Chip label={code} />
      <Box component="span" sx={{ fontSize: 13, color: "text.secondary", wordBreak: "break-all" }}>{link}</Box>
      <Tooltip title="Copiar o link">
        <IconButton
          size="small"
          aria-label="Copiar o link"
          onClick={() => void navigator.clipboard.writeText(link).then(() => show("Link copiado."))}
        >
          <ContentCopyOutlined fontSize="small" />
        </IconButton>
      </Tooltip>
      {toast}
    </Box>
  );
};

/** A paged table of a list of the partner (its companies, commissions or payouts). */
function usePage<T>(path: string, extra: Record<string, string | undefined> = {}, version = 0) {
  const [page, setPage] = useState(0);
  const key = JSON.stringify(extra);
  const load = useLoad((signal) => api.page<T>(path, { ...extra, page, size: 10 }, signal), [path, page, key, version]);
  return { ...load, page, setPage };
}

const Pager = ({ total, page, setPage }: { total: number; page: number; setPage: (page: number) => void }) =>
  total > 10 ? (
    <TablePagination component="div" count={total} page={page} rowsPerPage={10} rowsPerPageOptions={[10]} onPageChange={(_e, p) => setPage(p)} />
  ) : null;

const CompaniesTable = ({ base, linked }: { base: string; linked?: boolean }) => {
  const { data, error, page, setPage } = usePage<PartnerCompany>(`${base}/companies`);
  if (error) return <Alert severity="error">{error}</Alert>;
  if (!data) return <LinearProgress />;
  if (data.items.length === 0) return <Box sx={{ color: "text.secondary", py: 1 }}>Nenhuma empresa ainda.</Box>;
  return (
    <>
      <TableContainer>
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>Empresa</TableCell>
              <TableCell>Plano</TableCell>
              <TableCell>Assinatura</TableCell>
              <TableCell>Desde</TableCell>
              <TableCell align="right">Comissões</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {data.items.map((company) => (
              <TableRow
                key={company.id}
                hover
                {...(linked ? { component: RouterLink, to: `/companies/${company.id}`, sx: { textDecoration: "none" } } : {})}
              >
                <TableCell>
                  {company.tradeName}
                  <Box sx={{ fontSize: 12, color: "text.secondary" }}>{formatCnpj(company.cnpj)}</Box>
                </TableCell>
                <TableCell>{company.plan}</TableCell>
                <TableCell><SubscriptionChip status={company.subscriptionStatus} /></TableCell>
                <TableCell>{formatDate(company.partnerSince)}</TableCell>
                <TableCell align="right">{formatMoney(company.earned)}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableContainer>
      <Pager total={data.total} page={page} setPage={setPage} />
    </>
  );
};

const CommissionsTable = ({ base, version }: { base: string; version?: number }) => {
  const [unpaid, setUnpaid] = useState(false);
  const { data, error, page, setPage } = usePage<Commission>(`${base}/commissions`, { unpaid: unpaid ? "true" : undefined }, version);
  return (
    <>
      <FormControlLabel control={<Switch size="small" checked={unpaid} onChange={(e) => { setUnpaid(e.target.checked); setPage(0); }} />} label="Só as a pagar" />
      {error && <Alert severity="error">{error}</Alert>}
      {!data && !error && <LinearProgress />}
      {data && data.items.length === 0 && <Box sx={{ color: "text.secondary", py: 1 }}>Nenhuma comissão.</Box>}
      {data && data.items.length > 0 && (
        <TableContainer>
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>Data</TableCell>
                <TableCell>Empresa</TableCell>
                <TableCell>Fatura</TableCell>
                <TableCell align="right">Base</TableCell>
                <TableCell align="right">%</TableCell>
                <TableCell align="right">Comissão</TableCell>
                <TableCell>Repasse</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {data.items.map((c) => (
                <TableRow key={c.id}>
                  <TableCell>{formatDate(c.createdAt)}</TableCell>
                  <TableCell>{c.companyName}</TableCell>
                  <TableCell>nº {c.invoiceNumber} · {formatDate(c.periodStart)}</TableCell>
                  <TableCell align="right">{formatMoney(c.base)}</TableCell>
                  <TableCell align="right">{Number(c.percent).toLocaleString("pt-BR")}</TableCell>
                  <TableCell align="right" sx={{ color: Number(c.amount) < 0 ? "error.main" : undefined }}>
                    {formatMoney(c.amount)}
                    {Number(c.amount) < 0 && <Box sx={{ fontSize: 11 }}>reembolso</Box>}
                  </TableCell>
                  <TableCell>{c.payoutId ? <Chip size="small" color="success" variant="outlined" label="Pago" /> : <Chip size="small" variant="outlined" label="A pagar" />}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </TableContainer>
      )}
      {data && <Pager total={data.total} page={page} setPage={setPage} />}
    </>
  );
};

const PayoutsTable = ({ base, version }: { base: string; version?: number }) => {
  const { data, error, page, setPage } = usePage<Payout>(`${base}/payouts`, {}, version);
  if (error) return <Alert severity="error">{error}</Alert>;
  if (!data) return <LinearProgress />;
  if (data.items.length === 0) return <Box sx={{ color: "text.secondary", py: 1 }}>Nenhum repasse ainda.</Box>;
  return (
    <>
      <TableContainer>
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>Pago em</TableCell>
              <TableCell align="right">Valor</TableCell>
              <TableCell>Forma</TableCell>
              <TableCell>Referência</TableCell>
              <TableCell align="right">Comissões</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {data.items.map((p) => (
              <TableRow key={p.id}>
                <TableCell>{formatDate(p.paidAt)}</TableCell>
                <TableCell align="right">{formatMoney(p.amount)}</TableCell>
                <TableCell>{p.method}</TableCell>
                <TableCell>{p.reference ?? "—"}</TableCell>
                <TableCell align="right">{formatInteger(p.commissions)}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableContainer>
      <Pager total={data.total} page={page} setPage={setPage} />
    </>
  );
};

const Totals = ({ partner }: { partner: Partner }) => (
  <FieldGrid>
    <Field label="Comissão">{percentText(partner)}</Field>
    <Field label="Empresas">{formatInteger(partner.companies)}</Field>
    <Field label="A pagar">{formatMoney(partner.balance)}</Field>
    <Field label="Ganho no total">{formatMoney(partner.earned)}</Field>
  </FieldGrid>
);

/** One partner: the register, its accounts, companies, commissions and payouts. */
export const PartnerShow = () => {
  const { id = "" } = useParams();
  const { data, setData, error, loading, reload } = useLoad(() => api.get<PartnerDetail>(`/partners/${id}`), [id]);
  const [dialog, setDialog] = useState<"edit" | "payout" | "account" | null>(null);
  const [version, setVersion] = useState(0);
  const { show, toast } = useToast();
  const base = `/partners/${id}`;
  return (
    <>
      <Button component={RouterLink} to="/partners" startIcon={<ArrowBack />} sx={{ mb: 1 }}>
        Parceiros
      </Button>
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error">{error}</Alert>}
      {data && (
        <>
          <PageHeader
            title={data.name}
            subtitle={`${KIND_LABEL[data.kind]}${data.document ? ` · ${data.document}` : ""}`}
            actions={
              <>
                <Button variant="outlined" startIcon={<EditOutlined />} onClick={() => setDialog("edit")}>Editar</Button>
                <Button variant="contained" startIcon={<PaymentsOutlined />} disabled={Number(data.balance) <= 0} onClick={() => setDialog("payout")}>
                  Registrar repasse
                </Button>
              </>
            }
          />
          {data.status === "inactive" && <Alert severity="warning" sx={{ mb: 2 }}>Inativo: o código não liga empresas e as faturas pagas não geram comissão.</Alert>}
          <Section title="Parceiro">
            <Totals partner={data} />
            <FieldGrid>
              <Field label="E-mail">{data.email}</Field>
              <Field label="Telefone">{data.phone}</Field>
              <Field label="Chave Pix">{data.pixKey}</Field>
              <Field label="Cadastrado em">{formatDateTime(data.createdAt)}</Field>
            </FieldGrid>
            <Box sx={{ mt: 2 }}><ReferralLink code={data.referralCode} /></Box>
            {data.notes && <Box sx={{ mt: 2, color: "text.secondary", whiteSpace: "pre-line" }}>{data.notes}</Box>}
          </Section>
          <Section
            title="Acesso ao portal"
            action={<Button size="small" startIcon={<AddOutlined />} onClick={() => setDialog("account")}>Nova conta</Button>}
          >
            {data.accounts.length === 0 ? (
              <Box sx={{ color: "text.secondary" }}>Sem conta: crie uma para o parceiro acompanhar as empresas, as comissões e os repasses.</Box>
            ) : (
              <Table size="small">
                <TableBody>
                  {data.accounts.map((account) => (
                    <TableRow key={account.id}>
                      <TableCell>{account.name}</TableCell>
                      <TableCell>{account.email}</TableCell>
                      <TableCell><StatusChip status={account.status} /></TableCell>
                      <TableCell>{account.lastLoginAt ? `Último login ${formatDateTime(account.lastLoginAt)}` : "Nunca entrou"}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
          </Section>
          <Section title="Empresas"><CompaniesTable base={base} linked /></Section>
          <Section title="Comissões"><CommissionsTable base={base} version={version} /></Section>
          <Section title="Repasses"><PayoutsTable base={base} version={version} /></Section>
        </>
      )}
      {dialog === "edit" && data && (
        <PartnerDialog
          partner={data}
          onClose={() => setDialog(null)}
          onSaved={(partner) => {
            setData({ ...data, ...partner });
            show("Parceiro salvo.");
          }}
        />
      )}
      {dialog === "payout" && data && (
        <FormDialog
          title="Registrar repasse"
          text={<>O pagamento de <b>{formatMoney(data.balance)}</b>, feito fora do sistema{data.pixKey ? ` (Pix: ${data.pixKey})` : ""}, quita as comissões a pagar.</>}
          fields={[
            { name: "method", label: "Forma", required: true, initial: "Pix" },
            { name: "reference", label: "Referência (ex.: ID do Pix)" },
            { name: "paidAt", label: "Pago em", type: "date", initial: new Date().toLocaleDateString("sv-SE") },
          ]}
          confirm="Registrar"
          onClose={() => setDialog(null)}
          onSubmit={async (values) => {
            await api.post(`${base}/payouts`, { method: values.method, reference: values.reference || null, paidAt: values.paidAt || null });
            setDialog(null);
            setVersion((v) => v + 1);
            reload();
            show("Repasse registrado.");
          }}
        />
      )}
      {dialog === "account" && data && (
        <FormDialog
          title="Nova conta do parceiro"
          text="A conta entra no portal com senha e app autenticador e vê só as empresas, as comissões e os repasses deste parceiro."
          fields={[
            { name: "name", label: "Nome", required: true, initial: data.name },
            { name: "email", label: "E-mail", required: true, initial: data.email ?? "" },
            { name: "password", label: "Senha inicial", required: true, helper: "Entregue ao parceiro; ele pode trocar em Minha conta" },
          ]}
          confirm="Criar"
          onClose={() => setDialog(null)}
          onSubmit={async (values) => {
            await api.post("/accounts", { ...values, role: "partner", partnerId: data.id });
            setDialog(null);
            reload();
            show("Conta criada.");
          }}
        />
      )}
      {toast}
    </>
  );
};

/** The portal of a partner's account: its link, companies, commissions and payouts. */
export const PartnerPortal = () => {
  const { data, error, loading } = useLoad(() => api.get<Partner>("/partner"), []);
  return (
    <>
      <PageHeader title={data?.name ?? "Portal do parceiro"} subtitle="Suas empresas, comissões e repasses" />
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error">{error}</Alert>}
      {data && (
        <>
          <Section title="Seu link de indicação">
            <Box sx={{ mb: 2, color: "text.secondary" }}>
              Quem se cadastra por este link fica ligado a você; cada fatura paga por essas empresas rende {percentText(data)}.
            </Box>
            <ReferralLink code={data.referralCode} />
          </Section>
          <Section title="Resumo"><Totals partner={data} /></Section>
          <Section title="Empresas"><CompaniesTable base="/partner" /></Section>
          <Section title="Comissões"><CommissionsTable base="/partner" /></Section>
          <Section title="Repasses"><PayoutsTable base="/partner" /></Section>
        </>
      )}
    </>
  );
};

/** The partner of a company: shown on its page, linked or changed by the operator. */
export const CompanyPartner = ({
  company,
  partner,
  onChanged,
}: {
  company: string;
  partner: { id: string; name: string; since: string | null } | null;
  onChanged: () => void;
}) => {
  const [open, setOpen] = useState(false);
  const [choice, setChoice] = useState(partner?.id ?? "");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const partners = useLoad((signal) => (open ? api.page<Partner>("/partners", { status: "active", size: 100 }, signal) : Promise.resolve(null)), [open]);
  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      await api.put(`/companies/${company}/partner`, { partnerId: choice || null });
      setOpen(false);
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Section title="Parceiro" action={<Button size="small" onClick={() => { setChoice(partner?.id ?? ""); setOpen(true); }}>{partner ? "Trocar" : "Ligar parceiro"}</Button>}>
      {partner ? (
        <FieldGrid>
          <Field label="Parceiro"><RouterLink to={`/partners/${partner.id}`}>{partner.name}</RouterLink></Field>
          <Field label="Desde">{formatDate(partner.since)}</Field>
        </FieldGrid>
      ) : (
        <Box sx={{ color: "text.secondary" }}>Sem parceiro.</Box>
      )}
      <Dialog open={open} onClose={busy ? undefined : () => setOpen(false)} fullWidth maxWidth="xs">
        <DialogTitle>Parceiro da empresa</DialogTitle>
        <DialogContent>
          {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
          <Box sx={{ color: "text.secondary", mb: 2, fontSize: 14 }}>Um parceiro novo conta o prazo da comissão a partir de hoje.</Box>
          {partners.loading && <LinearProgress />}
          <TextField select fullWidth label="Parceiro" value={choice} onChange={(e) => setChoice(e.target.value)}>
            <MenuItem value="">Sem parceiro</MenuItem>
            {(partners.data?.items ?? []).map((p) => (
              <MenuItem key={p.id} value={p.id}>{p.name} · {p.referralCode}</MenuItem>
            ))}
          </TextField>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setOpen(false)} disabled={busy}>Cancelar</Button>
          <Button variant="contained" onClick={() => void save()} disabled={busy}>Salvar</Button>
        </DialogActions>
      </Dialog>
    </Section>
  );
};
