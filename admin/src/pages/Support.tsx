import { useRef, useState } from "react";
import { Link as RouterLink, useNavigate, useParams, useSearchParams } from "react-router-dom";

import {
  AddOutlined,
  ArrowBack,
  AttachFileOutlined,
  CheckCircleOutline,
  CloseOutlined,
  DescriptionOutlined,
  SearchOutlined,
  SendOutlined,
  SupportAgentOutlined,
} from "@mui/icons-material";
import {
  Alert,
  Autocomplete,
  Avatar,
  Box,
  Button,
  Card,
  CardContent,
  Chip,
  CircularProgress,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  IconButton,
  InputAdornment,
  LinearProgress,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { DataGrid, type GridColDef, type GridPaginationModel } from "@mui/x-data-grid";

import { api } from "../api";
import { ConfirmDialog, errorMessage, useToast } from "../components/common";
import { PageHeader } from "../components/Layout";
import { formatCnpj, formatDate, formatDateTime, formatInteger } from "../format";
import { useLoad } from "../useLoad";

/**
 * The support tickets of every company (04 §15): the operator answers and closes them, and opens
 * one for a user of a company. A message takes up to 5 images or PDF; the user hears of each
 * answer and of the close by e-mail, and may reopen a closed ticket within 7 days.
 */

type Status = "waiting_support" | "waiting_user" | "closed";
type Category = "question" | "problem" | "billing" | "suggestion";

export interface SupportTicket {
  id: string;
  number: number;
  companyId: string;
  companyName: string;
  user: { id: string; name: string; email: string } | null;
  subject: string;
  category: Category;
  status: Status;
  openedBy: "user" | "operator";
  lastAuthor: "user" | "operator" | null;
  lastMessageAt: string;
  messageCount: number;
  createdAt: string;
  closedAt: string | null;
  reopenUntil: string | null;
}

interface Attachment {
  id: string;
  fileName: string;
  contentType: string;
  size: number;
  url: string;
}

interface Message {
  id: string;
  author: "user" | "operator";
  authorName: string;
  body: string;
  createdAt: string;
  attachments: Attachment[];
}

interface TicketDetail extends SupportTicket {
  messages: Message[];
}

/** The status as the support sees it: waiting_support is the support's turn. */
const STATUS: Record<Status, { label: string; color: "warning" | "info" | "success" }> = {
  waiting_support: { label: "Aguardando o suporte", color: "warning" },
  waiting_user: { label: "Aguardando o cliente", color: "info" },
  closed: { label: "Encerrado", color: "success" },
};

const CATEGORIES: { value: Category; label: string }[] = [
  { value: "question", label: "Dúvida" },
  { value: "problem", label: "Problema" },
  { value: "billing", label: "Cobrança" },
  { value: "suggestion", label: "Sugestão" },
];
const categoryLabel = (value: Category) => CATEGORIES.find((c) => c.value === value)?.label ?? value;

const MAX_FILES = 5;
// 10 MB in all: the limit of a request (MAX_BODY_BYTES, 11 MB) with the envelope
const MAX_FILES_BYTES = 10 * 1024 * 1024;
const FILE_ACCEPT = "image/jpeg,image/png,image/gif,image/webp,application/pdf";

/** Why the files cannot be sent, or null (the API checks again). */
function filesProblem(files: File[]): string | null {
  if (files.length > MAX_FILES) return `Envie no máximo ${MAX_FILES} arquivos.`;
  if (files.reduce((sum, file) => sum + file.size, 0) > MAX_FILES_BYTES) return "Os arquivos devem somar até 10 MB.";
  for (const file of files) {
    if (file.size === 0) return `${file.name} está vazio.`;
    if (!FILE_ACCEPT.split(",").includes(file.type)) return `${file.name}: envie imagens (JPEG, PNG, GIF ou WebP) ou PDF.`;
  }
  return null;
}

function messageForm(fields: Record<string, string>, files: File[]): FormData {
  const form = new FormData();
  for (const [name, value] of Object.entries(fields)) form.append(name, value);
  for (const file of files) form.append("files", file, file.name);
  return form;
}

const formatSize = (bytes: number) =>
  bytes >= 1024 * 1024 ? `${(bytes / (1024 * 1024)).toLocaleString("pt-BR", { maximumFractionDigits: 1 })} MB` : bytes >= 1024 ? `${Math.round(bytes / 1024)} KB` : `${bytes} B`;

export const TicketStatusChip = ({ status }: { status: Status }) => (
  <Chip size="small" variant="outlined" label={STATUS[status].label} color={STATUS[status].color} />
);

const columns: GridColDef<SupportTicket>[] = [
  { field: "number", headerName: "Nº", width: 80, sortable: false, valueFormatter: (value) => `#${value}` },
  {
    field: "subject",
    headerName: "Assunto",
    flex: 1.6,
    minWidth: 220,
    sortable: false,
    renderCell: ({ row }) => (
      <Box sx={{ lineHeight: 1.3, py: 1, minWidth: 0 }}>
        <Typography variant="body2" noWrap>{row.subject}</Typography>
        <Typography variant="caption" color="text.secondary">{categoryLabel(row.category)}</Typography>
      </Box>
    ),
  },
  { field: "companyName", headerName: "Empresa", flex: 1, minWidth: 160, sortable: false },
  { field: "user", headerName: "Usuário", flex: 1, minWidth: 150, sortable: false, valueFormatter: (_, row) => row.user?.name ?? "—" },
  { field: "lastMessageAt", headerName: "Última atividade", width: 150, sortable: false, valueFormatter: (value) => formatDateTime(value) },
  { field: "status", headerName: "Situação", width: 190, sortable: false, renderCell: ({ row }) => <TicketStatusChip status={row.status} /> },
];

/** The tickets of every company; by default the open ones, the latest activity first. */
export const SupportList = () => {
  const navigate = useNavigate();
  const [params] = useSearchParams();
  const companyId = params.get("companyId") ?? "";
  const [q, setQ] = useState("");
  const [status, setStatus] = useState("open");
  const [category, setCategory] = useState("");
  const [opening, setOpening] = useState(false);
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 25 });
  const first = () => setPaging((p) => ({ ...p, page: 0 }));
  const { data, error, loading } = useLoad(
    () => api.page<SupportTicket>("/support/tickets", { q, status: status === "all" ? "" : status, category, companyId, page: paging.page, size: paging.pageSize }),
    [q, status, category, companyId, paging.page, paging.pageSize],
  );

  return (
    <>
      <PageHeader
        title="Suporte"
        subtitle={data ? `${formatInteger(data.total)} chamados` : " "}
        actions={
          <Button variant="contained" startIcon={<AddOutlined />} onClick={() => setOpening(true)}>
            Abrir chamado
          </Button>
        }
      />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap", alignItems: "center" }}>
        <TextField
          placeholder="Assunto, empresa, CNPJ ou número"
          value={q}
          onChange={(e) => {
            setQ(e.target.value);
            first();
          }}
          sx={{ minWidth: 300, flexGrow: { xs: 1, sm: 0 } }}
          InputProps={{ startAdornment: <InputAdornment position="start"><SearchOutlined fontSize="small" /></InputAdornment> }}
        />
        <TextField select label="Situação" value={status} onChange={(e) => (setStatus(e.target.value), first())} sx={{ minWidth: 210 }}>
          <MenuItem value="open">Abertos</MenuItem>
          <MenuItem value="waiting_support">Aguardando o suporte</MenuItem>
          <MenuItem value="waiting_user">Aguardando o cliente</MenuItem>
          <MenuItem value="closed">Encerrados</MenuItem>
          <MenuItem value="all">Todos</MenuItem>
        </TextField>
        <TextField select label="Categoria" value={category} onChange={(e) => (setCategory(e.target.value), first())} sx={{ minWidth: 160 }}>
          <MenuItem value="">Todas</MenuItem>
          {CATEGORIES.map((c) => (
            <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>
          ))}
        </TextField>
        {companyId && <Chip label={`Somente ${data?.items[0]?.companyName ?? "a empresa escolhida"}`} onDelete={() => navigate("/support")} />}
      </Box>
      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
      <Card>
        <DataGrid
          autoHeight
          rows={data?.items ?? []}
          columns={columns}
          rowCount={data?.total ?? 0}
          loading={loading}
          paginationMode="server"
          paginationModel={paging}
          onPaginationModelChange={setPaging}
          pageSizeOptions={[25, 50, 100]}
          getRowHeight={() => "auto"}
          disableColumnMenu
          disableRowSelectionOnClick
          onRowClick={({ row }) => navigate(`/support/${row.id}`)}
          sx={{ border: 0, "& .MuiDataGrid-row": { cursor: "pointer" }, "& .MuiDataGrid-cell": { display: "flex", alignItems: "center" } }}
        />
      </Card>
      {opening && <NewTicketDialog onClose={() => setOpening(false)} onOpened={(ticket) => navigate(`/support/${ticket.id}`)} />}
    </>
  );
};

/** The files chosen for a message: add more, remove each. */
const FilePicker = ({ files, onChange, disabled }: { files: File[]; onChange: (files: File[]) => void; disabled?: boolean }) => {
  const input = useRef<HTMLInputElement>(null);
  return (
    <Box>
      <input
        ref={input}
        type="file"
        multiple
        hidden
        accept={FILE_ACCEPT}
        onChange={(e) => {
          onChange([...files, ...Array.from(e.target.files ?? [])]);
          e.target.value = "";
        }}
      />
      {files.length > 0 && (
        <Stack direction="row" sx={{ flexWrap: "wrap", gap: 1, mb: 1 }}>
          {files.map((file, index) => (
            <Chip
              key={`${file.name}-${index}`}
              size="small"
              icon={<AttachFileOutlined />}
              label={`${file.name} · ${formatSize(file.size)}`}
              onDelete={() => onChange(files.filter((_, i) => i !== index))}
            />
          ))}
        </Stack>
      )}
      <Button size="small" startIcon={<AttachFileOutlined />} disabled={disabled || files.length >= MAX_FILES} onClick={() => input.current?.click()}>
        Anexar
      </Button>
      <Typography variant="caption" color="text.secondary" sx={{ ml: 1 }}>
        Até {MAX_FILES} imagens ou PDF, 10 MB no total.
      </Typography>
    </Box>
  );
};

interface CompanyOption {
  id: string;
  cnpj: string;
  tradeName: string;
}

interface CompanyUsers {
  users: { userId: string; name: string; email: string; status: string }[];
}

/** Opens a ticket for a user of a company (the company fixed when given). */
export const NewTicketDialog = ({
  company: fixed,
  onClose,
  onOpened,
}: {
  company?: CompanyOption;
  onClose: () => void;
  onOpened: (ticket: TicketDetail) => void;
}) => {
  const [company, setCompany] = useState<CompanyOption | null>(fixed ?? null);
  const [search, setSearch] = useState("");
  const [userId, setUserId] = useState("");
  const [subject, setSubject] = useState("");
  const [category, setCategory] = useState<Category>("question");
  const [body, setBody] = useState("");
  const [files, setFiles] = useState<File[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const companies = useLoad(
    () => (fixed ? Promise.resolve({ items: [fixed], total: 1 }) : api.page<CompanyOption>("/companies", { q: search, size: 20 })),
    [search, fixed?.id],
  );
  const users = useLoad(
    () => (company ? api.get<CompanyUsers>(`/companies/${company.id}`).then((c) => c.users) : Promise.resolve([])),
    [company?.id],
  );
  const problem = filesProblem(files);
  const ready = !!company && !!userId && subject.trim() !== "" && body.trim() !== "" && !problem && !busy;

  const submit = async () => {
    if (!company || !ready) return;
    setBusy(true);
    setError(null);
    try {
      const ticket = await api.post<TicketDetail>(
        "/support/tickets",
        messageForm({ companyId: company.id, userId, subject: subject.trim(), category, body: body.trim() }, files),
      );
      onOpened(ticket);
      onClose();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="sm">
      <DialogTitle>Abrir chamado</DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ pt: 1 }}>
          <Typography variant="body2" color="text.secondary">
            O chamado fica com o usuário escolhido, que recebe um e-mail e responde pelo sistema.
          </Typography>
          {(error || problem) && <Alert severity="error">{problem ?? error}</Alert>}
          <Autocomplete
            options={companies.data?.items ?? []}
            value={company}
            disabled={!!fixed}
            loading={companies.loading}
            filterOptions={(options) => options}
            getOptionLabel={(option) => `${option.tradeName} · ${formatCnpj(option.cnpj)}`}
            isOptionEqualToValue={(a, b) => a.id === b.id}
            onInputChange={(_, value, reason) => reason === "input" && setSearch(value)}
            onChange={(_, value) => {
              setCompany(value);
              setUserId("");
            }}
            renderInput={(params) => <TextField {...params} label="Empresa" placeholder="Nome ou CNPJ" />}
          />
          <TextField select label="Usuário" value={userId} disabled={!company || users.loading} onChange={(e) => setUserId(e.target.value)}>
            {(users.data ?? []).map((u) => (
              <MenuItem key={u.userId} value={u.userId}>
                {u.name} · {u.email}
              </MenuItem>
            ))}
          </TextField>
          <Box sx={{ display: "grid", gap: 2, gridTemplateColumns: { xs: "1fr", sm: "1fr 11rem" } }}>
            <TextField label="Assunto" value={subject} inputProps={{ maxLength: 200 }} onChange={(e) => setSubject(e.target.value)} />
            <TextField select label="Categoria" value={category} onChange={(e) => setCategory(e.target.value as Category)}>
              {CATEGORIES.map((c) => (
                <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>
              ))}
            </TextField>
          </Box>
          <TextField label="Mensagem" value={body} multiline minRows={5} inputProps={{ maxLength: 10000 }} onChange={(e) => setBody(e.target.value)} />
          <FilePicker files={files} onChange={setFiles} disabled={busy} />
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose} disabled={busy}>Cancelar</Button>
        <Button variant="contained" onClick={submit} disabled={!ready} startIcon={busy ? <CircularProgress size={16} /> : <SendOutlined />}>
          Abrir chamado
        </Button>
      </DialogActions>
    </Dialog>
  );
};

/** The files of a message: images as thumbnails, the others as links. */
const MessageFiles = ({ files }: { files: Attachment[] }) =>
  files.length === 0 ? null : (
    <Stack direction="row" sx={{ flexWrap: "wrap", gap: 1, mt: 1.5 }}>
      {files.map((file) =>
        file.contentType.startsWith("image/") ? (
          <Box key={file.id} component="a" href={file.url} target="_blank" rel="noreferrer" title={file.fileName}>
            <Box component="img" src={file.url} alt={file.fileName} sx={{ width: 128, height: 96, objectFit: "cover", borderRadius: 1, border: 1, borderColor: "divider", display: "block" }} />
          </Box>
        ) : (
          <Chip
            key={file.id}
            component="a"
            href={file.url}
            target="_blank"
            rel="noreferrer"
            clickable
            icon={<DescriptionOutlined />}
            label={`${file.fileName} · ${formatSize(file.size)}`}
            variant="outlined"
          />
        ),
      )}
    </Stack>
  );

/** The conversation: the support on the right, the company on the left. */
const Thread = ({ messages }: { messages: Message[] }) => (
  <Stack spacing={2}>
    {messages.map((m) => {
      const support = m.author === "operator";
      return (
        <Box key={m.id} sx={{ display: "flex", gap: 1.5, flexDirection: support ? "row-reverse" : "row" }}>
          <Avatar sx={{ width: 36, height: 36, fontSize: 14, bgcolor: support ? "primary.main" : "grey.500" }}>
            {support ? <SupportAgentOutlined fontSize="small" /> : m.authorName.trim().charAt(0).toUpperCase() || "?"}
          </Avatar>
          <Card
            variant="outlined"
            sx={{ maxWidth: "min(42rem, 85%)", bgcolor: support ? "action.hover" : "background.paper" }}
          >
            <CardContent sx={{ py: 1.5, "&:last-child": { pb: 1.5 } }}>
              <Typography variant="caption" color="text.secondary" component="div" sx={{ mb: 0.5, textAlign: support ? "right" : "left" }}>
                <b>{m.authorName}</b>
                {support ? " · Suporte" : ""} · {formatDateTime(m.createdAt)}
              </Typography>
              <Typography variant="body2" sx={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{m.body}</Typography>
              <MessageFiles files={m.attachments} />
            </CardContent>
          </Card>
        </Box>
      );
    })}
  </Stack>
);

/** One ticket: the conversation, the answer and the close. */
export const SupportShow = () => {
  const { id = "" } = useParams();
  const { data, setData, error, loading } = useLoad(() => api.get<TicketDetail>(`/support/tickets/${id}`), [id]);
  const [body, setBody] = useState("");
  const [files, setFiles] = useState<File[]>([]);
  const [sending, setSending] = useState(false);
  const [sendError, setSendError] = useState<string | null>(null);
  const [closing, setClosing] = useState(false);
  const { show, toast } = useToast();
  const problem = filesProblem(files);

  const send = async () => {
    setSending(true);
    setSendError(null);
    try {
      setData(await api.post<TicketDetail>(`/support/tickets/${id}/messages`, messageForm({ body: body.trim() }, files)));
      setBody("");
      setFiles([]);
      show("Resposta enviada; o usuário recebe um e-mail.");
    } catch (e) {
      setSendError(errorMessage(e));
    } finally {
      setSending(false);
    }
  };

  return (
    <>
      <Button component={RouterLink} to="/support" startIcon={<ArrowBack />} sx={{ mb: 1 }}>
        Suporte
      </Button>
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error">{error}</Alert>}
      {data && (
        <Box sx={{ maxWidth: 960 }}>
          <PageHeader
            title={`#${data.number} · ${data.subject}`}
            subtitle={
              <>
                <RouterLink to={`/companies/${data.companyId}`}>{data.companyName}</RouterLink>
                {data.user ? ` · ${data.user.name} (${data.user.email})` : " · usuário excluído"} · aberto em {formatDate(data.createdAt)}
                {data.openedBy === "operator" ? " pelo suporte" : ""}
              </>
            }
            actions={
              data.status !== "closed" && (
                <Button variant="outlined" color="success" startIcon={<CheckCircleOutline />} onClick={() => setClosing(true)}>
                  Encerrar
                </Button>
              )
            }
          />
          <Stack direction="row" spacing={1} sx={{ mt: -2, mb: 3 }}>
            <TicketStatusChip status={data.status} />
            <Chip size="small" label={categoryLabel(data.category)} />
          </Stack>
          {data.status === "closed" && (
            <Alert severity="success" sx={{ mb: 2 }}>
              Encerrado em {formatDateTime(data.closedAt)}. O usuário pode reabri-lo respondendo até {formatDate(data.reopenUntil)}; uma resposta do suporte também o reabre.
            </Alert>
          )}
          <Thread messages={data.messages} />
          <Card sx={{ mt: 3 }}>
            <CardContent>
              <Stack spacing={1.5}>
                {(sendError || problem) && (
                  <Alert severity="error" action={<IconButton size="small" onClick={() => setSendError(null)}><CloseOutlined fontSize="small" /></IconButton>}>
                    {problem ?? sendError}
                  </Alert>
                )}
                <TextField
                  label={data.status === "closed" ? "Responder (reabre o chamado)" : "Responder"}
                  value={body}
                  multiline
                  minRows={4}
                  inputProps={{ maxLength: 10000 }}
                  onChange={(e) => setBody(e.target.value)}
                  disabled={!data.user}
                  helperText={data.user ? undefined : "A conta do usuário foi excluída: não há a quem responder."}
                />
                <Box sx={{ display: "flex", justifyContent: "space-between", alignItems: "flex-start", gap: 2, flexWrap: "wrap" }}>
                  <FilePicker files={files} onChange={setFiles} disabled={sending} />
                  <Button variant="contained" startIcon={sending ? <CircularProgress size={16} /> : <SendOutlined />} disabled={!data.user || body.trim() === "" || !!problem || sending} onClick={send}>
                    Enviar
                  </Button>
                </Box>
              </Stack>
            </CardContent>
          </Card>
        </Box>
      )}
      <ConfirmDialog
        open={closing}
        title="Encerrar o chamado?"
        text="O usuário recebe um e-mail e pode reabri-lo respondendo em até 7 dias."
        confirm="Encerrar"
        onClose={() => setClosing(false)}
        onConfirm={async () => {
          setData(await api.post<TicketDetail>(`/support/tickets/${id}/close`));
          show("Chamado encerrado.");
        }}
      />
      {toast}
    </>
  );
};
