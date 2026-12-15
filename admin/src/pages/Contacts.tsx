import { useState } from "react";
import { Link as RouterLink, useNavigate, useParams } from "react-router-dom";

import {
  ArrowBack,
  CheckCircleOutlined,
  CloseOutlined,
  MailOutlineOutlined,
  PhoneOutlined,
  ReplayOutlined,
  SearchOutlined,
  SendOutlined,
  SupportAgentOutlined,
} from "@mui/icons-material";
import {
  Alert,
  Avatar,
  Box,
  Button,
  Card,
  CardContent,
  Chip,
  CircularProgress,
  IconButton,
  InputAdornment,
  LinearProgress,
  Link,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { type GridColDef, type GridPaginationModel } from "@mui/x-data-grid";

import { api } from "../api";
import { ConfirmDialog, errorMessage, useToast } from "../components/common";
import { PageHeader } from "../components/Layout";
import { ServerDataGrid } from "../components/ServerDataGrid";
import { formatDateTime, formatInteger } from "../format";
import { useDebounced, useLoad } from "../useLoad";

/**
 * Contact form messages submitted from decisao.net: operators inspect each entry, reply by
 * e-mail (keeping the full reply history), and close or reopen entries.
 */

type ContactStatus = "open" | "replied" | "closed";
type ContactLocale = "pt-br" | "en" | "es";

export interface ContactMessage {
  id: string;
  number: number;
  name: string;
  email: string;
  phone: string | null;
  subject: string;
  locale: ContactLocale;
  status: ContactStatus;
  replyCount: number;
  lastActivityAt: string;
  repliedAt: string | null;
  closedAt: string | null;
  createdAt: string;
}

interface ContactReply {
  id: string;
  authorName: string;
  body: string;
  createdAt: string;
}

interface ContactMessageDetail extends ContactMessage {
  message: string;
  ip: string | null;
  replies: ContactReply[];
}

const STATUS: Record<ContactStatus, { label: string; color: "warning" | "info" | "success" }> = {
  open: { label: "Aguardando resposta", color: "warning" },
  replied: { label: "Respondido", color: "info" },
  closed: { label: "Encerrado", color: "success" },
};

const LOCALE_LABEL: Record<ContactLocale, string> = {
  "pt-br": "PT-BR",
  en: "EN",
  es: "ES",
};

export const ContactStatusChip = ({ status }: { status: ContactStatus }) => (
  <Chip size="small" variant="outlined" label={STATUS[status].label} color={STATUS[status].color} />
);

const columns: GridColDef<ContactMessage>[] = [
  { field: "number", headerName: "Nº", width: 80, sortable: false, valueFormatter: (value) => `#${value}` },
  {
    field: "subject",
    headerName: "Assunto",
    flex: 1.5,
    minWidth: 220,
    sortable: false,
    renderCell: ({ row }) => (
      <Box sx={{ lineHeight: 1.3, py: 1, minWidth: 0 }}>
        <Typography variant="body2" noWrap>
          {row.subject}
        </Typography>
        <Typography variant="caption" color="text.secondary">
          {LOCALE_LABEL[row.locale] ?? row.locale}
          {row.replyCount > 0 ? ` · ${row.replyCount} ${row.replyCount === 1 ? "resposta" : "respostas"}` : ""}
        </Typography>
      </Box>
    ),
  },
  {
    field: "name",
    headerName: "Remetente",
    flex: 1.2,
    minWidth: 200,
    sortable: false,
    renderCell: ({ row }) => (
      <Box sx={{ lineHeight: 1.3, py: 1, minWidth: 0 }}>
        <Typography variant="body2" noWrap>
          {row.name}
        </Typography>
        <Typography variant="caption" color="text.secondary" noWrap sx={{ display: "block" }}>
          {row.email}
        </Typography>
      </Box>
    ),
  },
  {
    field: "phone",
    headerName: "Telefone",
    width: 150,
    sortable: false,
    valueFormatter: (value) => (value ? String(value) : "—"),
  },
  {
    field: "lastActivityAt",
    headerName: "Última atividade",
    width: 150,
    sortable: false,
    valueFormatter: (value) => formatDateTime(value),
  },
  {
    field: "status",
    headerName: "Situação",
    width: 190,
    sortable: false,
    renderCell: ({ row }) => <ContactStatusChip status={row.status} />,
  },
];

/** All contact form entries; by default open and replied ones, latest activity first. */
export const ContactList = () => {
  const navigate = useNavigate();
  const [q, setQ] = useState("");
  const debouncedQ = useDebounced(q);
  const [status, setStatus] = useState("active");
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 25 });
  const first = () => setPaging((p) => ({ ...p, page: 0 }));

  const { data, error, loading } = useLoad(
    (signal) =>
      api.page<ContactMessage>(
        "/contacts",
        { q: debouncedQ, status: status === "all" ? "" : status, page: paging.page, size: paging.pageSize },
        signal,
      ),
    [debouncedQ, status, paging.page, paging.pageSize],
  );

  return (
    <>
      <PageHeader
        title="Contatos"
        subtitle={data ? `${formatInteger(data.total)} mensagens do site` : " "}
      />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap", alignItems: "center" }}>
        <TextField
          placeholder="Nome, e-mail, telefone, assunto ou número"
          value={q}
          onChange={(e) => {
            setQ(e.target.value);
            first();
          }}
          sx={{ minWidth: 320, flexGrow: { xs: 1, sm: 0 } }}
          slotProps={{ input: {
            startAdornment: (
              <InputAdornment position="start">
                <SearchOutlined fontSize="small" />
              </InputAdornment>
            ),
          } }}
        />
        <TextField
          select
          label="Situação"
          value={status}
          onChange={(e) => {
            setStatus(e.target.value);
            first();
          }}
          sx={{ minWidth: 210 }}
        >
          <MenuItem value="active">Abertos</MenuItem>
          <MenuItem value="open">Aguardando resposta</MenuItem>
          <MenuItem value="replied">Respondidos</MenuItem>
          <MenuItem value="closed">Encerrados</MenuItem>
          <MenuItem value="all">Todos</MenuItem>
        </TextField>
      </Box>
      {error && (
        <Alert severity="error" sx={{ mb: 2 }}>
          {error}
        </Alert>
      )}
      <ServerDataGrid
        rows={data?.items ?? []}
        columns={columns}
        total={data?.total ?? 0}
        loading={loading}
        paging={paging}
        onPagingChange={setPaging}
        getRowHeight={() => "auto"}
        onRowSelect={(row) => navigate(`/contacts/${row.id}`)}
        sx={{ "& .MuiDataGrid-cell": { display: "flex", alignItems: "center" } }}
      />
    </>
  );
};

/** One contact entry: visitor details, original message, reply thread, reply form and close/reopen. */
export const ContactShow = () => {
  const { id = "" } = useParams();
  const { data, setData, error, loading } = useLoad(
    (signal) => api.get<ContactMessageDetail>(`/contacts/${id}`, signal),
    [id],
  );
  const [body, setBody] = useState("");
  const [sending, setSending] = useState(false);
  const [sendError, setSendError] = useState<string | null>(null);
  const [closing, setClosing] = useState(false);
  const [reopening, setReopening] = useState(false);
  const { show, toast } = useToast();

  const send = async () => {
    if (body.trim() === "") return;
    setSending(true);
    setSendError(null);
    try {
      setData(await api.post<ContactMessageDetail>(`/contacts/${id}/replies`, { body: body.trim() }));
      setBody("");
      show("Resposta enviada por e-mail.");
    } catch (e) {
      setSendError(errorMessage(e));
    } finally {
      setSending(false);
    }
  };

  const reopen = async () => {
    setReopening(true);
    setSendError(null);
    try {
      setData(await api.post<ContactMessageDetail>(`/contacts/${id}/reopen`));
      show("Contato reaberto.");
    } catch (e) {
      setSendError(errorMessage(e));
    } finally {
      setReopening(false);
    }
  };

  return (
    <>
      <Button component={RouterLink} to="/contacts" startIcon={<ArrowBack />} sx={{ mb: 1 }}>
        Contatos
      </Button>
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error">{error}</Alert>}
      {data && (
        <Box sx={{ maxWidth: 960 }}>
          <PageHeader
            title={`#${data.number} · ${data.subject}`}
            subtitle={
              <Stack direction="row" spacing={1.5} sx={{ flexWrap: "wrap", alignItems: "center", mt: 0.5 }} useFlexGap>
                <span>{data.name}</span>
                <Link
                  href={`mailto:${data.email}?subject=${encodeURIComponent(`Re: ${data.subject}`)}`}
                  sx={{ display: "inline-flex", alignItems: "center", gap: 0.5 }}
                >
                  <MailOutlineOutlined sx={{ fontSize: 16 }} />
                  {data.email}
                </Link>
                {data.phone && (
                  <Link
                    href={`tel:${data.phone.replace(/[^\d+]/g, "")}`}
                    sx={{ display: "inline-flex", alignItems: "center", gap: 0.5 }}
                  >
                    <PhoneOutlined sx={{ fontSize: 16 }} />
                    {data.phone}
                  </Link>
                )}
                <span>· recebido em {formatDateTime(data.createdAt)}</span>
              </Stack>
            }
            actions={
              data.status !== "closed" ? (
                <Button
                  variant="outlined"
                  color="success"
                  startIcon={<CheckCircleOutlined />}
                  onClick={() => setClosing(true)}
                >
                  Encerrar
                </Button>
              ) : (
                <Button
                  variant="outlined"
                  startIcon={reopening ? <CircularProgress size={16} /> : <ReplayOutlined />}
                  disabled={reopening}
                  onClick={reopen}
                >
                  Reabrir
                </Button>
              )
            }
          />
          <Stack direction="row" spacing={1} sx={{ mt: -2, mb: 3, alignItems: "center", flexWrap: "wrap" }} useFlexGap>
            <ContactStatusChip status={data.status} />
            <Chip size="small" label={LOCALE_LABEL[data.locale] ?? data.locale} />
            {data.ip && (
              <Typography variant="caption" color="text.secondary">
                IP {data.ip}
              </Typography>
            )}
          </Stack>
          {data.status === "closed" && (
            <Alert severity="success" sx={{ mb: 2 }}>
              Encerrado em {formatDateTime(data.closedAt)}. Enviar uma resposta ou clicar em Reabrir volta o contato para aberto.
            </Alert>
          )}

          {/* Conversation: visitor message on the left, operator replies on the right */}
          <Stack spacing={2}>
            <Box sx={{ display: "flex", gap: 1.5, flexDirection: "row" }}>
              <Avatar sx={{ width: 36, height: 36, fontSize: 14, bgcolor: "grey.500" }}>
                {data.name.trim().charAt(0).toUpperCase() || "?"}
              </Avatar>
              <Card variant="outlined" sx={{ maxWidth: "min(44rem, 85%)", bgcolor: "background.paper" }}>
                <CardContent sx={{ py: 1.5, "&:last-child": { pb: 1.5 } }}>
                  <Typography variant="caption" color="text.secondary" component="div" sx={{ mb: 0.5 }}>
                    <b>{data.name}</b> · {data.email} · {formatDateTime(data.createdAt)}
                  </Typography>
                  <Typography variant="body2" sx={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>
                    {data.message}
                  </Typography>
                </CardContent>
              </Card>
            </Box>

            {data.replies.map((reply) => (
              <Box key={reply.id} sx={{ display: "flex", gap: 1.5, flexDirection: "row-reverse" }}>
                <Avatar sx={{ width: 36, height: 36, fontSize: 14, bgcolor: "primary.main" }}>
                  <SupportAgentOutlined fontSize="small" />
                </Avatar>
                <Card variant="outlined" sx={{ maxWidth: "min(44rem, 85%)", bgcolor: "action.hover" }}>
                  <CardContent sx={{ py: 1.5, "&:last-child": { pb: 1.5 } }}>
                    <Typography variant="caption" color="text.secondary" component="div" sx={{ mb: 0.5, textAlign: "right" }}>
                      <b>{reply.authorName}</b> · Equipe · {formatDateTime(reply.createdAt)}
                    </Typography>
                    <Typography variant="body2" sx={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>
                      {reply.body}
                    </Typography>
                  </CardContent>
                </Card>
              </Box>
            ))}
          </Stack>

          <Card sx={{ mt: 3 }}>
            <CardContent>
              <Stack spacing={1.5}>
                {sendError && (
                  <Alert
                    severity="error"
                    action={
                      <IconButton size="small" onClick={() => setSendError(null)}>
                        <CloseOutlined fontSize="small" />
                      </IconButton>
                    }
                  >
                    {sendError}
                  </Alert>
                )}
                <TextField
                  label={data.status === "closed" ? "Responder por e-mail (reabre o contato)" : "Responder por e-mail"}
                  value={body}
                  multiline
                  minRows={4}
                  slotProps={{ htmlInput: { maxLength: 10000 } }}
                  onChange={(e) => setBody(e.target.value)}
                  helperText={`A resposta será enviada por e-mail para ${data.email}.`}
                />
                <Box sx={{ display: "flex", justifyContent: "flex-end" }}>
                  <Button
                    variant="contained"
                    startIcon={sending ? <CircularProgress size={16} /> : <SendOutlined />}
                    disabled={body.trim() === "" || sending}
                    onClick={send}
                  >
                    Enviar resposta
                  </Button>
                </Box>
              </Stack>
            </CardContent>
          </Card>
        </Box>
      )}
      <ConfirmDialog
        open={closing}
        title="Encerrar o contato?"
        text="O contato sairá da fila de abertos. Você pode reabri-lo depois se precisar."
        confirm="Encerrar"
        onClose={() => setClosing(false)}
        onConfirm={async () => {
          setData(await api.post<ContactMessageDetail>(`/contacts/${id}/close`));
          show("Contato encerrado.");
        }}
      />
      {toast}
    </>
  );
};
