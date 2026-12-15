import { useEffect, useState, type FormEvent } from "react";
import { Link as RouterLink } from "react-router-dom";

import { CloudUploadOutlined, DeleteOutlined, DescriptionOutlined, RefreshOutlined } from "@mui/icons-material";
import {
  Alert,
  Box,
  Button,
  Card,
  Chip,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  FormControlLabel,
  LinearProgress,
  Link,
  MenuItem,
  Switch,
  TextField,
} from "@mui/material";
import { DataGrid, type GridColDef, type GridPaginationModel } from "@mui/x-data-grid";

import { api, request } from "../api";
import { ConfirmDialog, errorMessage, Field, FieldGrid, Section, useToast } from "../components/common";
import { FormDialog } from "../components/FormDialog";
import { PageHeader } from "../components/Layout";
import { formatCnpj, formatDate, formatDateTime, formatInteger, formatMoney } from "../format";
import { useLoad } from "../useLoad";

/** The issuer of the NFS-e of the subscriptions: decisao.net (docs/11 §8). */
interface PlatformFiscal {
  available: boolean;
  cnpj: string | null;
  legalName: string | null;
  tradeName: string | null;
  municipalRegistration: string | null;
  taxRegime: string;
  email: string | null;
  phone: string | null;
  address: Record<"zipCode" | "street" | "number" | "complement" | "district" | "city" | "cityIbgeCode" | "state", string | null>;
  nfse: {
    enabled: boolean;
    environment: "homologacao" | "producao";
    nationalCode: string | null;
    municipalCode: string | null;
    issRate: string | null;
    specialRegime: number;
    description: string;
    provider: string | null;
    cityEnvironments: string[];
    cityCredentials: string[];
  };
  certificate: { subject: string | null; cnpj: string | null; issuer: string | null; validUntil: string; daysLeft: number; expired: boolean; uploadedAt: string | null } | null;
  syncedAt: string | null;
  missing: string[];
}

export interface PlatformDocument {
  id: string;
  companyId: string;
  sourceId: string;
  sourceCode: string;
  environment: string;
  status: string;
  number: string | null;
  verificationCode: string | null;
  linkUrl: string | null;
  customerName: string | null;
  amount: string;
  messages: { code: string; description: string; correction: string | null }[];
  authorizedAt: string | null;
  cancelReason: string | null;
  cancelledAt: string | null;
  createdAt: string;
}

const MISSING: Record<string, string> = {
  cnpj: "o CNPJ",
  legalName: "a razão social",
  email: "o e-mail",
  address: "o endereço completo, com o código IBGE da cidade",
  municipalRegistration: "a inscrição municipal",
  nationalCode: "o código de tributação nacional do serviço",
  city: "uma cidade atendida pela emissão (a ACBr API não atende a cidade do emitente)",
  prefectureCredentials: "uma cidade que não peça credenciais da prefeitura (ainda não aceitas para a plataforma)",
  certificate: "o certificado digital A1",
  certificateExpired: "um certificado dentro da validade",
};

const REGIMES: Record<string, string> = {
  simples_nacional: "Simples Nacional",
  simples_excesso: "Simples Nacional, excesso de sublimite",
  mei: "MEI",
  lucro_presumido: "Lucro presumido",
  lucro_real: "Lucro real",
};

export const NFSE_STATUS: Record<string, { label: string; color: "success" | "error" | "warning" | "default" | "info" }> = {
  pending: { label: "Processando", color: "info" },
  authorized: { label: "Autorizada", color: "success" },
  rejected: { label: "Rejeitada", color: "error" },
  error: { label: "Erro", color: "error" },
  cancelling: { label: "Cancelando", color: "warning" },
  cancelled: { label: "Cancelada", color: "default" },
};

export const NFSeChip = ({ status }: { status: string }) => {
  const known = NFSE_STATUS[status] ?? { label: status, color: "default" as const };
  return <Chip size="small" variant="outlined" label={known.label} color={known.color} />;
};

/** Opens the PDF or the XML of a nota: the API answers a link to the storage. */
export const openFile = async (path: string) => {
  const tab = window.open("", "_blank");
  if (tab) tab.opener = null;
  try {
    const file = await api.get<{ url: string; fileName: string }>(path);
    const parsed = new URL(file.url);
    if (parsed.protocol !== "https:" && parsed.protocol !== "http:") {
      tab?.close();
      return;
    }
    if (tab) tab.location.href = parsed.toString();
    else window.open(parsed.toString(), "_blank", "noopener,noreferrer");
  } catch (err) {
    tab?.close();
    throw err;
  }
};

type Form = Record<string, string>;

const formOf = (s: PlatformFiscal): Form => ({
  cnpj: s.cnpj ?? "",
  legalName: s.legalName ?? "",
  tradeName: s.tradeName ?? "",
  municipalRegistration: s.municipalRegistration ?? "",
  taxRegime: s.taxRegime,
  email: s.email ?? "",
  phone: s.phone ?? "",
  ...Object.fromEntries(Object.entries(s.address).map(([k, v]) => [k, v ?? ""])),
  environment: s.nfse.environment,
  nationalCode: s.nfse.nationalCode ?? "",
  municipalCode: s.nfse.municipalCode ?? "",
  issRate: s.nfse.issRate ?? "",
  specialRegime: String(s.nfse.specialRegime),
  description: s.nfse.description,
});

const bodyOf = (f: Form, enabled: boolean, confirmProduction: boolean) => ({
  cnpj: f.cnpj || undefined,
  legalName: f.legalName,
  tradeName: f.tradeName,
  municipalRegistration: f.municipalRegistration,
  taxRegime: f.taxRegime,
  email: f.email,
  phone: f.phone,
  address: {
    zipCode: f.zipCode,
    street: f.street,
    number: f.number,
    complement: f.complement,
    district: f.district,
    city: f.city,
    cityIbgeCode: f.cityIbgeCode,
    state: f.state,
  },
  nfse: {
    enabled,
    environment: f.environment,
    nationalCode: f.nationalCode,
    municipalCode: f.municipalCode,
    issRate: f.issRate.replace(",", ".") || null,
    specialRegime: Number(f.specialRegime) || 0,
    description: f.description,
  },
  confirmProduction,
});

/** Admin › Fiscal: the issuer, its certificate and the NFS-e issued to the companies. */
export const FiscalPage = () => {
  const { data, setData, error, loading } = useLoad(() => api.get<PlatformFiscal>("/fiscal/settings"), []);
  const [form, setForm] = useState<Form | null>(null);
  const [enabled, setEnabled] = useState(false);
  const [saving, setSaving] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [production, setProduction] = useState(false);
  const { show, toast } = useToast();

  useEffect(() => {
    if (data) {
      setForm(formOf(data));
      setEnabled(data.nfse.enabled);
    }
  }, [data]);

  const save = async (confirmProduction: boolean) => {
    if (!form || !data) return;
    if (form.environment === "producao" && data.nfse.environment !== "producao" && !confirmProduction) {
      setProduction(true);
      return;
    }
    setSaving(true);
    setProblem(null);
    try {
      setData(await api.put<PlatformFiscal>("/fiscal/settings", bodyOf(form, enabled, confirmProduction)));
      show("Emitente salvo.");
    } catch (e) {
      setProblem(errorMessage(e));
    } finally {
      setSaving(false);
    }
  };
  const submit = (event: FormEvent) => {
    event.preventDefault();
    void save(false);
  };
  const field = (name: string, label: string, props: { helper?: string; maxLength?: number; disabled?: boolean } = {}) => (
    <TextField
      label={label}
      value={form?.[name] ?? ""}
      onChange={(e) => setForm((f) => (f ? { ...f, [name]: e.target.value } : f))}
      helperText={props.helper}
      disabled={props.disabled}
      slotProps={{ htmlInput: { maxLength: props.maxLength ?? 255 } }}
      fullWidth
    />
  );

  return (
    <>
      <PageHeader title="Fiscal" subtitle="A NFS-e das mensalidades, emitida pela decisao.net às empresas quando a fatura é paga" />
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
      {data && !data.available && (
        <Alert severity="warning" sx={{ mb: 2 }}>
          A conta da ACBr API não está configurada neste servidor: a emissão está desligada.
        </Alert>
      )}
      {data && data.missing.length > 0 && (
        <Alert severity="info" sx={{ mb: 2 }}>
          Para emitir, falta: {data.missing.map((m) => MISSING[m] ?? m).join("; ")}.
        </Alert>
      )}
      {data && form && (
        <form onSubmit={submit}>
          <Section
            title="Emitente"
            action={data.syncedAt && <Chip size="small" variant="outlined" label={`Enviado à ACBr em ${formatDateTime(data.syncedAt)}`} />}
          >
            {problem && <Alert severity="error" sx={{ mb: 2 }}>{problem}</Alert>}
            <FieldGrid>
              {field("cnpj", "CNPJ", { disabled: !!data.certificate, helper: data.certificate ? "Remova o certificado para trocar" : undefined, maxLength: 18 })}
              {field("legalName", "Razão social")}
              {field("tradeName", "Nome fantasia")}
              {field("municipalRegistration", "Inscrição municipal", { maxLength: 50 })}
              <TextField select label="Regime" value={form.taxRegime} onChange={(e) => setForm({ ...form, taxRegime: e.target.value })} fullWidth>
                {Object.entries(REGIMES).map(([value, label]) => (
                  <MenuItem key={value} value={value}>
                    {label}
                  </MenuItem>
                ))}
              </TextField>
              {field("email", "E-mail")}
              {field("phone", "Telefone", { maxLength: 30 })}
              {field("zipCode", "CEP", { maxLength: 9 })}
              {field("street", "Logradouro")}
              {field("number", "Número")}
              {field("complement", "Complemento")}
              {field("district", "Bairro")}
              {field("city", "Cidade")}
              {field("cityIbgeCode", "Código IBGE da cidade", { maxLength: 7 })}
              {field("state", "UF", { maxLength: 2 })}
            </FieldGrid>
          </Section>
          <Section title="NFS-e da mensalidade">
            <FormControlLabel control={<Switch checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />} label="Emitir a NFS-e quando a fatura for paga" sx={{ mb: 2 }} />
            <FieldGrid>
              <TextField select label="Ambiente" value={form.environment} onChange={(e) => setForm({ ...form, environment: e.target.value })} fullWidth>
                <MenuItem value="homologacao">Homologação (sem valor fiscal)</MenuItem>
                <MenuItem value="producao">Produção</MenuItem>
              </TextField>
              {field("nationalCode", "Código de tributação nacional", { helper: "cTribNac, 6 dígitos (ex.: 01.05.01)", maxLength: 8 })}
              {field("municipalCode", "Código municipal", { maxLength: 20 })}
              {field("issRate", "Alíquota do ISS (%)", { maxLength: 5 })}
              {field("specialRegime", "Regime especial (regEspTrib)", { helper: "0: nenhum", maxLength: 1 })}
              <Field label="Provedor da cidade">{data.nfse.provider ?? "—"}</Field>
            </FieldGrid>
            <Box sx={{ mt: 2 }}>
              <TextField
                label="Descrição do serviço"
                value={form.description}
                onChange={(e) => setForm({ ...form, description: e.target.value })}
                helperText="Vem antes do plano, do período e do número da fatura"
                slotProps={{ htmlInput: { maxLength: 500 } }}
                multiline
                minRows={2}
                fullWidth
              />
            </Box>
            <Box sx={{ display: "flex", justifyContent: "flex-end", mt: 2 }}>
              <Button type="submit" variant="contained" disabled={saving}>
                Salvar
              </Button>
            </Box>
          </Section>
        </form>
      )}
      {data && <CertificateSection settings={data} onChange={setData} />}
      <DocumentsSection />
      <ConfirmDialog
        open={production}
        title="Emitir em produção"
        text="Em produção, as NFS-e têm valor fiscal e são enviadas à prefeitura de verdade."
        confirm="Passar para produção"
        danger
        onClose={() => setProduction(false)}
        onConfirm={() => save(true)}
      />
      {toast}
    </>
  );
};

/** The certificate A1 of decisao.net: its validity, sent again or removed. */
const CertificateSection = ({ settings, onChange }: { settings: PlatformFiscal; onChange: (s: PlatformFiscal) => void }) => {
  const [upload, setUpload] = useState(false);
  const [remove, setRemove] = useState(false);
  const { show, toast } = useToast();
  const c = settings.certificate;
  return (
    <Section
      title="Certificado digital"
      action={
        <Box sx={{ display: "flex", gap: 1 }}>
          <Button startIcon={<CloudUploadOutlined />} onClick={() => setUpload(true)} disabled={!settings.available}>
            {c ? "Trocar" : "Enviar"}
          </Button>
          {c && (
            <Button color="error" startIcon={<DeleteOutlined />} onClick={() => setRemove(true)}>
              Remover
            </Button>
          )}
        </Box>
      }
    >
      {c ? (
        <FieldGrid>
          <Field label="Titular">{c.subject}</Field>
          <Field label="CNPJ">{formatCnpj(c.cnpj)}</Field>
          <Field label="Emissor">{c.issuer}</Field>
          <Field label="Validade">
            {formatDate(c.validUntil)}{" "}
            <Chip
              size="small"
              variant="outlined"
              color={c.expired ? "error" : c.daysLeft <= 30 ? "warning" : "success"}
              label={c.expired ? "Vencido" : `${formatInteger(c.daysLeft)} dias`}
            />
          </Field>
        </FieldGrid>
      ) : (
        <Alert severity="info">Envie o certificado A1 (.pfx ou .p12) da decisao.net. O arquivo e a senha vão para a ACBr API e não ficam aqui.</Alert>
      )}
      {upload && <CertificateDialog onClose={() => setUpload(false)} onDone={(s) => (onChange(s), setUpload(false), show("Certificado enviado."))} />}
      <ConfirmDialog
        open={remove}
        title="Remover o certificado"
        text="Sem o certificado, nenhuma NFS-e é emitida até um novo ser enviado."
        confirm="Remover"
        danger
        onClose={() => setRemove(false)}
        onConfirm={async () => {
          await request("DELETE", "/fiscal/certificate");
          onChange(await api.get<PlatformFiscal>("/fiscal/settings"));
          show("Certificado removido.");
        }}
      />
      {toast}
    </Section>
  );
};

const CertificateDialog = ({ onClose, onDone }: { onClose: () => void; onDone: (s: PlatformFiscal) => void }) => {
  const [file, setFile] = useState<File | null>(null);
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!file) return;
    setBusy(true);
    setError(null);
    const body = new FormData();
    body.append("file", file);
    body.append("password", password);
    try {
      onDone((await request<PlatformFiscal>("PUT", "/fiscal/certificate", body)).data);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="xs">
      <form onSubmit={submit}>
        <DialogTitle>Certificado A1 da decisao.net</DialogTitle>
        <DialogContent>
          {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
          <Box sx={{ display: "flex", flexDirection: "column", gap: 2, mt: 1 }}>
            <Button variant="outlined" component="label" startIcon={<CloudUploadOutlined />}>
              {file ? file.name : "Escolher o arquivo .pfx"}
              <input hidden type="file" accept=".pfx,.p12,application/x-pkcs12" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
            </Button>
            <TextField label="Senha do certificado" type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="off" required />
          </Box>
        </DialogContent>
        <DialogActions>
          <Button onClick={onClose} disabled={busy}>
            Cancelar
          </Button>
          <Button type="submit" variant="contained" disabled={busy || !file || !password}>
            Enviar
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
};

const documentColumns: GridColDef<PlatformDocument>[] = [
  { field: "number", headerName: "Nº", width: 90, sortable: false, valueFormatter: (value) => value ?? "—" },
  {
    field: "customerName",
    headerName: "Empresa",
    flex: 1.3,
    minWidth: 180,
    sortable: false,
    renderCell: ({ row }) => (
      <Link component={RouterLink} to={`/companies/${row.companyId}`} onClick={(e) => e.stopPropagation()}>
        {row.customerName ?? formatCnpj(row.companyId)}
      </Link>
    ),
  },
  {
    field: "sourceCode",
    headerName: "Fatura",
    width: 90,
    sortable: false,
    renderCell: ({ row }) => (
      <Link component={RouterLink} to={`/invoices?open=${row.sourceId}`} onClick={(e) => e.stopPropagation()}>
        {row.sourceCode}
      </Link>
    ),
  },
  { field: "amount", headerName: "Valor", width: 110, type: "number", sortable: false, valueFormatter: (value) => formatMoney(value) },
  { field: "status", headerName: "Situação", width: 130, sortable: false, renderCell: ({ row }) => <NFSeChip status={row.status} /> },
  { field: "environment", headerName: "Ambiente", width: 120, sortable: false, valueFormatter: (value) => (value === "producao" ? "Produção" : "Homologação") },
  { field: "createdAt", headerName: "Emitida em", width: 150, sortable: false, valueFormatter: (value) => formatDateTime(value) },
];

/** The NFS-e issued to the companies, the newest first. */
const DocumentsSection = () => {
  const [status, setStatus] = useState("");
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 25 });
  const [open, setOpen] = useState<string | null>(null);
  const { data, error, loading, reload } = useLoad(
    () => api.page<PlatformDocument>("/fiscal-documents", { status, page: paging.page, size: paging.pageSize }),
    [status, paging.page, paging.pageSize],
  );
  return (
    <Section
      title="NFS-e emitidas"
      action={
        <TextField
          select
          size="small"
          label="Situação"
          value={status}
          onChange={(e) => {
            setStatus(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 160 }}
        >
          <MenuItem value="">Todas</MenuItem>
          {Object.entries(NFSE_STATUS).map(([value, { label }]) => (
            <MenuItem key={value} value={value}>
              {label}
            </MenuItem>
          ))}
        </TextField>
      }
    >
      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
      <Card variant="outlined">
        <DataGrid
          autoHeight
          rows={data?.items ?? []}
          columns={documentColumns}
          rowCount={data?.total ?? 0}
          loading={loading}
          paginationMode="server"
          paginationModel={paging}
          onPaginationModelChange={setPaging}
          pageSizeOptions={[25, 50, 100]}
          disableColumnMenu
          disableRowSelectionOnClick
          onRowClick={({ row }) => setOpen(row.id)}
          localeText={{ noRowsLabel: "Nenhuma NFS-e" }}
          sx={{ border: 0, "& .MuiDataGrid-row": { cursor: "pointer" } }}
        />
      </Card>
      {open && <DocumentDialog id={open} onClose={() => setOpen(null)} onChanged={reload} />}
    </Section>
  );
};

/** One NFS-e: its messages, the files, the refresh and the cancellation. */
export const DocumentDialog = ({ id, onClose, onChanged }: { id: string; onClose: () => void; onChanged?: () => void }) => {
  const { data, setData, error, loading } = useLoad(() => api.get<PlatformDocument>(`/fiscal-documents/${id}`), [id]);
  const [cancel, setCancel] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const { show, toast } = useToast();
  const act = async (fn: () => Promise<void>) => {
    setProblem(null);
    try {
      await fn();
    } catch (e) {
      setProblem(errorMessage(e));
    }
  };
  const files = data && ["authorized", "cancelling", "cancelled"].includes(data.status);
  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="sm">
      <DialogTitle>{data ? `NFS-e ${data.number ?? "(sem número)"} · fatura ${data.sourceCode}` : "NFS-e"}</DialogTitle>
      <DialogContent>
        {loading && !data && <LinearProgress />}
        {(error || problem) && <Alert severity="error" sx={{ mb: 2 }}>{error ?? problem}</Alert>}
        {data && (
          <>
            <FieldGrid>
              <Field label="Situação"><NFSeChip status={data.status} /></Field>
              <Field label="Empresa">{data.customerName}</Field>
              <Field label="Valor">{formatMoney(data.amount)}</Field>
              <Field label="Ambiente">{data.environment === "producao" ? "Produção" : "Homologação"}</Field>
              <Field label="Autorizada em">{formatDateTime(data.authorizedAt)}</Field>
              <Field label="Código de verificação">{data.verificationCode}</Field>
              {data.cancelledAt && <Field label="Cancelada em">{formatDateTime(data.cancelledAt)}</Field>}
              {data.cancelReason && <Field label="Motivo do cancelamento">{data.cancelReason}</Field>}
            </FieldGrid>
            {data.messages.length > 0 && (
              <Alert severity={data.status === "authorized" ? "info" : "warning"} sx={{ mt: 2 }}>
                {data.messages.map((m, i) => (
                  <div key={i}>
                    {m.code && <b>{m.code} </b>}
                    {m.description}
                    {m.correction && ` (${m.correction})`}
                  </div>
                ))}
              </Alert>
            )}
          </>
        )}
      </DialogContent>
      <DialogActions sx={{ flexWrap: "wrap", gap: 1 }}>
        {files && (
          <>
            <Button startIcon={<DescriptionOutlined />} onClick={() => act(() => openFile(`/fiscal-documents/${id}/pdf`))}>
              PDF
            </Button>
            <Button onClick={() => act(() => openFile(`/fiscal-documents/${id}/xml`))}>XML</Button>
          </>
        )}
        {data && ["pending", "cancelling"].includes(data.status) && (
          <Button
            startIcon={<RefreshOutlined />}
            onClick={() =>
              act(async () => {
                setData(await api.post<PlatformDocument>(`/fiscal-documents/${id}/refresh`));
                onChanged?.();
              })
            }
          >
            Consultar
          </Button>
        )}
        {data?.status === "authorized" && (
          <Button color="error" onClick={() => setCancel(true)}>
            Cancelar a NFS-e
          </Button>
        )}
        <Box sx={{ flexGrow: 1 }} />
        <Button onClick={onClose}>Fechar</Button>
      </DialogActions>
      {cancel && (
        <FormDialog
          title="Cancelar a NFS-e"
          text="O cancelamento vai à prefeitura e não pode ser desfeito. Depois, a NFS-e da fatura pode ser emitida de novo."
          fields={[
            { name: "reason", label: "Motivo (15 a 255 caracteres)", type: "multiline", required: true },
            { name: "code", label: "Código do cancelamento (se a prefeitura pedir)" },
          ]}
          confirm="Cancelar a NFS-e"
          danger
          onClose={() => setCancel(false)}
          onSubmit={async (v) => {
            setData(await api.post<PlatformDocument>(`/fiscal-documents/${id}/cancel`, { reason: v.reason, code: v.code || null }));
            setCancel(false);
            show("Cancelamento enviado.");
            onChanged?.();
          }}
        />
      )}
      {toast}
    </Dialog>
  );
};
