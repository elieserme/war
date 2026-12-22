import { useState } from "react";
import { Link as RouterLink, useNavigate, useParams } from "react-router-dom";

import { ArrowBack, BlockOutlined, LockOpenOutlined, SearchOutlined, SupportAgentOutlined } from "@mui/icons-material";
import {
  Alert,
  Box,
  Button,
  Chip,
  InputAdornment,
  LinearProgress,
  MenuItem,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  TextField,
} from "@mui/material";
import { type GridColDef, type GridPaginationModel } from "@mui/x-data-grid";

import { api } from "../api";
import { ConfirmDialog, Field, FieldGrid, Section, StatusChip, useToast } from "../components/common";
import { PageHeader } from "../components/Layout";
import { ServerDataGrid } from "../components/ServerDataGrid";
import { formatCnpj, formatDateTime, formatInteger, roleLabel, SUBSCRIPTION_STATUS } from "../format";
import { type Invoice, InvoiceTable } from "./Invoices";
import { NewTicketDialog } from "./Support";
import { CompanyPartner } from "./Partners";
import { CompanyGroup } from "./CompanyGroup";
import { type Subscription, SubscriptionChip, SubscriptionSection } from "./SubscriptionSection";
import { useDebounced, useLoad } from "../useLoad";

export interface PlatformCompany {
  id: string;
  cnpj: string;
  tradeName: string;
  legalName: string;
  status: string;
  email: string | null;
  createdAt: string | null;
  lastAccessAt: string | null;
  blockedAt: string | null;
  blockedReason: string | null;
  members: number;
  owners: string | null;
  plan: string | null;
  subscriptionStatus: string | null;
  trialEndsAt: string | null;
  partner: { id: string; name: string; since: string | null } | null;
}

interface CompanyDetail extends PlatformCompany {
  stores: number;
  subscription: Subscription | null;
  invoices: Invoice[];
  users: {
    userId: string;
    name: string;
    email: string;
    status: string;
    roles: string[];
    blockedAt: string | null;
    lastLoginAt: string | null;
  }[];
}

const columns: GridColDef<PlatformCompany>[] = [
  { field: "tradeName", headerName: "Empresa", flex: 1.4, minWidth: 180, sortable: false },
  { field: "cnpj", headerName: "CNPJ", width: 170, sortable: false, valueFormatter: (value) => formatCnpj(value) },
  { field: "owners", headerName: "Dono", flex: 1.2, minWidth: 180, sortable: false, valueFormatter: (value) => value ?? "—" },
  { field: "plan", headerName: "Plano", width: 130, sortable: false, valueFormatter: (value) => value ?? "—" },
  {
    field: "subscriptionStatus",
    headerName: "Assinatura",
    width: 140,
    sortable: false,
    renderCell: ({ value }) => <SubscriptionChip status={value} />,
  },
  { field: "members", headerName: "Usuários", width: 90, type: "number", sortable: false },
  { field: "status", headerName: "Situação", width: 120, sortable: false, renderCell: ({ value }) => <StatusChip status={value} /> },
  { field: "lastAccessAt", headerName: "Último acesso", width: 150, sortable: false, valueFormatter: (value) => formatDateTime(value) },
  { field: "createdAt", headerName: "Criada em", width: 150, sortable: false, valueFormatter: (value) => formatDateTime(value) },
];

/** Every company of the SaaS, the newest first, with a search and the status. */
export const CompanyList = () => {
  const navigate = useNavigate();
  const [q, setQ] = useState("");
  const debouncedQ = useDebounced(q);
  const [status, setStatus] = useState("");
  const [subscription, setSubscription] = useState("");
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 25 });
  const { data, error, loading } = useLoad(
    (signal) => api.page<PlatformCompany>("/companies", { q: debouncedQ, status, subscription, page: paging.page, size: paging.pageSize }, signal),
    [debouncedQ, status, subscription, paging.page, paging.pageSize],
  );

  return (
    <>
      <PageHeader title="Empresas" subtitle={data ? `${formatInteger(data.total)} empresas` : " "} />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap" }}>
        <TextField
          placeholder="Nome, CNPJ ou e-mail"
          value={q}
          onChange={(e) => {
            setQ(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 280, flexGrow: { xs: 1, sm: 0 } }}
          slotProps={{ input: { startAdornment: <InputAdornment position="start"><SearchOutlined fontSize="small" /></InputAdornment> } }}
        />
        <TextField
          select
          label="Situação"
          value={status}
          onChange={(e) => {
            setStatus(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 160 }}
        >
          <MenuItem value="">Todas</MenuItem>
          <MenuItem value="active">Ativas</MenuItem>
          <MenuItem value="suspended">Bloqueadas</MenuItem>
          <MenuItem value="cancelled">Canceladas</MenuItem>
        </TextField>
        <TextField
          select
          label="Assinatura"
          value={subscription}
          onChange={(e) => {
            setSubscription(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 180 }}
        >
          <MenuItem value="">Todas</MenuItem>
          {Object.entries(SUBSCRIPTION_STATUS).map(([value, { label }]) => (
            <MenuItem key={value} value={value}>
              {label}
            </MenuItem>
          ))}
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
        onRowSelect={(row) => navigate(`/companies/${row.id}`)}
      />
    </>
  );
};

/** One company: its registration, its users and the block. */
export const CompanyShow = () => {
  const { id = "" } = useParams();
  const { data, setData, error, loading, reload } = useLoad(() => api.get<CompanyDetail>(`/companies/${id}`), [id]);
  const [dialog, setDialog] = useState<"block" | "unblock" | null>(null);
  const [openingTicket, setOpeningTicket] = useState(false);
  const navigate = useNavigate();
  const { show, toast } = useToast();

  return (
    <>
      <Button component={RouterLink} to="/companies" startIcon={<ArrowBack />} sx={{ mb: 1 }}>
        Empresas
      </Button>
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error">{error}</Alert>}
      {data && data.id === id && (
        <>
          <PageHeader
            title={data.tradeName}
            subtitle={`${data.legalName} · ${formatCnpj(data.cnpj)}`}
            actions={
              <>
                <Button variant="outlined" component={RouterLink} to={`/support?companyId=${data.id}`}>
                  Chamados
                </Button>
                <Button variant="outlined" startIcon={<SupportAgentOutlined />} onClick={() => setOpeningTicket(true)}>
                  Abrir chamado
                </Button>
              {data.status === "active" ? (
                <Button color="error" variant="outlined" startIcon={<BlockOutlined />} onClick={() => setDialog("block")}>
                  Bloquear empresa
                </Button>
              ) : data.status === "suspended" ? (
                <Button variant="contained" startIcon={<LockOpenOutlined />} onClick={() => setDialog("unblock")}>
                  Desbloquear
                </Button>
              ) : null}
              </>
            }
          />
          {data.status === "suspended" && (
            <Alert severity="error" sx={{ mb: 2 }}>
              Bloqueada em {formatDateTime(data.blockedAt)}: {data.blockedReason}
            </Alert>
          )}
          <CompanyGroup key={data.id + data.status} id={data.id} refresh={reload} />
          <Section title="Empresa">
            <FieldGrid>
              <Field label="Situação"><StatusChip status={data.status} /></Field>
              <Field label="E-mail">{data.email}</Field>
              <Field label="Criada em">{formatDateTime(data.createdAt)}</Field>
              <Field label="Último acesso">{formatDateTime(data.lastAccessAt)}</Field>
              <Field label="Usuários ativos">{formatInteger(data.members)}</Field>
              <Field label="Lojas">{formatInteger(data.stores)}</Field>
            </FieldGrid>
          </Section>
          {data.subscription && <SubscriptionSection company={data.id} subscription={data.subscription} onChanged={(d) => setData(d as CompanyDetail)} />}
          {data.subscription && <CompanyPartner company={data.id} partner={data.partner} onChanged={reload} />}
          {data.subscription && (
            <Section title="Faturas">
              <InvoiceTable invoices={data.invoices} onChanged={reload} />
            </Section>
          )}
          <Section title="Usuários">
            <TableContainer>
              <Table size="small">
                <TableHead>
                  <TableRow>
                    <TableCell>Nome</TableCell>
                    <TableCell>E-mail</TableCell>
                    <TableCell>Papéis</TableCell>
                    <TableCell>Na empresa</TableCell>
                    <TableCell>Último login</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {data.users.map((user) => (
                    <TableRow key={user.userId} hover component={RouterLink} to={`/users/${user.userId}`} sx={{ textDecoration: "none" }}>
                      <TableCell>
                        {user.name} {user.blockedAt && <Chip size="small" color="error" label="Conta bloqueada" sx={{ ml: 1 }} />}
                      </TableCell>
                      <TableCell>{user.email}</TableCell>
                      <TableCell>{user.roles.map(roleLabel).join(", ") || "—"}</TableCell>
                      <TableCell><StatusChip status={user.status} /></TableCell>
                      <TableCell>{formatDateTime(user.lastLoginAt)}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </TableContainer>
          </Section>
        </>
      )}
      <ConfirmDialog
        open={dialog === "block"}
        title="Bloquear a empresa?"
        text="Ninguém entra mais nela e as sessões abertas acabam. Os dados ficam como estão; desbloquear devolve o acesso."
        confirm="Bloquear"
        danger
        reason
        onClose={() => setDialog(null)}
        onConfirm={async (reason) => {
          setData(await api.post<CompanyDetail>(`/companies/${id}/block`, { reason }));
          show("Empresa bloqueada.");
        }}
      />
      <ConfirmDialog
        open={dialog === "unblock"}
        title="Desbloquear a empresa?"
        text="Os usuários dela voltam a entrar."
        confirm="Desbloquear"
        onClose={() => setDialog(null)}
        onConfirm={async () => {
          setData(await api.post<CompanyDetail>(`/companies/${id}/unblock`));
          show("Empresa desbloqueada.");
        }}
      />
      {openingTicket && data && (
        <NewTicketDialog
          company={{ id: data.id, cnpj: data.cnpj, tradeName: data.tradeName }}
          onClose={() => setOpeningTicket(false)}
          onOpened={(ticket) => navigate(`/support/${ticket.id}`)}
        />
      )}
      {toast}
    </>
  );
};
