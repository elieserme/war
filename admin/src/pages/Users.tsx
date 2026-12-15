import { useState } from "react";
import { Link as RouterLink, useNavigate, useParams } from "react-router-dom";

import {
  ArrowBack,
  BlockOutlined,
  LinkOffOutlined,
  LinkOutlined,
  LockOpenOutlined,
  LogoutOutlined,
  SearchOutlined,
  ShieldOutlined,
} from "@mui/icons-material";
import {
  Alert,
  Box,
  Button,
  Chip,
  FormControlLabel,
  InputAdornment,
  LinearProgress,
  Switch,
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
import { formatCnpj, formatDateTime, formatInteger, roleLabel } from "../format";
import { useDebounced, useLoad } from "../useLoad";

interface PlatformUser {
  id: string;
  name: string;
  email: string;
  createdAt: string | null;
  lastLoginAt: string | null;
  blockedAt: string | null;
  blockedReason: string | null;
  mfaEnabled: boolean;
  socialLoginEnabled: boolean;
  socialLoginDisabledAt: string | null;
  socialLoginDisabledBy: "owner" | "platform" | null;
  socialProviders: ("google" | "apple")[];
  companies: number;
}

const providerNames = { google: "Google", apple: "Apple" };

interface UserDetail extends PlatformUser {
  sessions: number;
  memberships: { companyId: string; tradeName: string; companyStatus: string; status: string; roles: string[] }[];
}

const columns: GridColDef<PlatformUser>[] = [
  { field: "name", headerName: "Nome", flex: 1, minWidth: 160, sortable: false },
  { field: "email", headerName: "E-mail", flex: 1.3, minWidth: 200, sortable: false },
  { field: "companies", headerName: "Empresas", width: 100, type: "number", sortable: false },
  {
    field: "blockedAt",
    headerName: "Situação",
    width: 120,
    sortable: false,
    renderCell: ({ value }) => <StatusChip status={value ? "blocked" : "active"} />,
  },
  { field: "lastLoginAt", headerName: "Último login", width: 150, sortable: false, valueFormatter: (value) => formatDateTime(value) },
  { field: "createdAt", headerName: "Criada em", width: 150, sortable: false, valueFormatter: (value) => formatDateTime(value) },
];

/** The user accounts of every company. */
export const UserList = () => {
  const navigate = useNavigate();
  const [q, setQ] = useState("");
  const debouncedQ = useDebounced(q);
  const [blocked, setBlocked] = useState(false);
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 25 });
  const { data, error, loading } = useLoad(
    (signal) => api.page<PlatformUser>("/users", { q: debouncedQ, blocked, page: paging.page, size: paging.pageSize }, signal),
    [debouncedQ, blocked, paging.page, paging.pageSize],
  );

  return (
    <>
      <PageHeader title="Contas de usuário" subtitle={data ? `${formatInteger(data.total)} contas` : " "} />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap", alignItems: "center" }}>
        <TextField
          placeholder="Nome ou e-mail"
          value={q}
          onChange={(e) => {
            setQ(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 280, flexGrow: { xs: 1, sm: 0 } }}
          slotProps={{ input: { startAdornment: <InputAdornment position="start"><SearchOutlined fontSize="small" /></InputAdornment> } }}
        />
        <FormControlLabel
          control={
            <Switch
              checked={blocked}
              onChange={(e) => {
                setBlocked(e.target.checked);
                setPaging((p) => ({ ...p, page: 0 }));
              }}
            />
          }
          label="Só as bloqueadas"
        />
      </Box>
      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
      <ServerDataGrid
        rows={data?.items ?? []}
        columns={columns}
        total={data?.total ?? 0}
        loading={loading}
        paging={paging}
        onPagingChange={setPaging}
        onRowSelect={(row) => navigate(`/users/${row.id}`)}
      />
    </>
  );
};

/** One user account: its companies, its sessions and the block. */
export const UserShow = () => {
  const { id = "" } = useParams();
  const { data, setData, error, loading } = useLoad(() => api.get<UserDetail>(`/users/${id}`), [id]);
  const [dialog, setDialog] = useState<"block" | "unblock" | "signout" | "mfa" | "social-off" | "social-on" | null>(null);
  const { show, toast } = useToast();

  return (
    <>
      <Button component={RouterLink} to="/users" startIcon={<ArrowBack />} sx={{ mb: 1 }}>
        Contas de usuário
      </Button>
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error">{error}</Alert>}
      {data && (
        <>
          <PageHeader
            title={data.name}
            subtitle={data.email}
            actions={
              <>
                <Button variant="outlined" startIcon={<LogoutOutlined />} onClick={() => setDialog("signout")} disabled={data.sessions === 0}>
                  Encerrar sessões
                </Button>
                {data.mfaEnabled && (
                  <Button color="warning" variant="outlined" startIcon={<ShieldOutlined />} onClick={() => setDialog("mfa")}>
                    Desativar 2 etapas
                  </Button>
                )}
                {data.socialLoginEnabled ? (
                  <Button color="warning" variant="outlined" startIcon={<LinkOffOutlined />} onClick={() => setDialog("social-off")}>
                    Desativar login social
                  </Button>
                ) : (
                  <Button variant="outlined" startIcon={<LinkOutlined />} onClick={() => setDialog("social-on")}>
                    Reativar login social
                  </Button>
                )}
                {data.blockedAt ? (
                  <Button variant="contained" startIcon={<LockOpenOutlined />} onClick={() => setDialog("unblock")}>
                    Desbloquear
                  </Button>
                ) : (
                  <Button color="error" variant="outlined" startIcon={<BlockOutlined />} onClick={() => setDialog("block")}>
                    Bloquear conta
                  </Button>
                )}
              </>
            }
          />
          {data.blockedAt && (
            <Alert severity="error" sx={{ mb: 2 }}>
              Bloqueada em {formatDateTime(data.blockedAt)}: {data.blockedReason}
            </Alert>
          )}
          <Section title="Conta">
            <FieldGrid>
              <Field label="Situação"><StatusChip status={data.blockedAt ? "blocked" : "active"} /></Field>
              <Field label="Criada em">{formatDateTime(data.createdAt)}</Field>
              <Field label="Último login">{formatDateTime(data.lastLoginAt)}</Field>
              <Field label="Sessões abertas">{formatInteger(data.sessions)}</Field>
              <Field label="Verificação em duas etapas">
                {data.mfaEnabled ? <Chip size="small" color="success" label="Ativa" /> : "Desativada"}
              </Field>
              <Field label="Login com Google e Apple">
                {data.socialLoginEnabled
                  ? data.socialProviders.length
                    ? data.socialProviders.map((p) => <Chip key={p} size="small" label={providerNames[p]} sx={{ mr: 0.5 }} />)
                    : "Permitido, nenhuma conta vinculada"
                  : `Desativado em ${formatDateTime(data.socialLoginDisabledAt)} ${data.socialLoginDisabledBy === "platform" ? "pelo suporte" : "pelo dono da empresa"}`}
              </Field>
            </FieldGrid>
          </Section>
          <Section title="Empresas">
            <TableContainer>
              <Table size="small">
                <TableHead>
                  <TableRow>
                    <TableCell>Empresa</TableCell>
                    <TableCell>CNPJ</TableCell>
                    <TableCell>Papéis</TableCell>
                    <TableCell>Na empresa</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {data.memberships.map((m) => (
                    <TableRow key={m.companyId} hover component={RouterLink} to={`/companies/${m.companyId}`} sx={{ textDecoration: "none" }}>
                      <TableCell>
                        {m.tradeName} {m.companyStatus !== "active" && <Chip size="small" label="Empresa bloqueada" color="error" sx={{ ml: 1 }} />}
                      </TableCell>
                      <TableCell>{formatCnpj(m.companyId)}</TableCell>
                      <TableCell>{m.roles.map(roleLabel).join(", ") || "—"}</TableCell>
                      <TableCell><StatusChip status={m.status} /></TableCell>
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
        title="Bloquear a conta?"
        text="A pessoa não entra em nenhuma empresa e as sessões abertas acabam."
        confirm="Bloquear"
        danger
        reason
        onClose={() => setDialog(null)}
        onConfirm={async (reason) => {
          setData(await api.post<UserDetail>(`/users/${id}/block`, { reason }));
          show("Conta bloqueada.");
        }}
      />
      <ConfirmDialog
        open={dialog === "unblock"}
        title="Desbloquear a conta?"
        text="A pessoa volta a entrar nas empresas dela."
        confirm="Desbloquear"
        onClose={() => setDialog(null)}
        onConfirm={async () => {
          setData(await api.post<UserDetail>(`/users/${id}/unblock`));
          show("Conta desbloqueada.");
        }}
      />
      <ConfirmDialog
        open={dialog === "signout"}
        title="Encerrar as sessões?"
        text="Todos os aparelhos saem; a pessoa entra de novo com a senha."
        confirm="Encerrar"
        onClose={() => setDialog(null)}
        onConfirm={async () => {
          setData(await api.post<UserDetail>(`/users/${id}/signout`));
          show("Sessões encerradas.");
        }}
      />
      <ConfirmDialog
        open={dialog === "mfa"}
        title="Desativar a verificação em duas etapas?"
        text="Só numa emergência, depois de conferir que é a própria pessoa quem pede (perdeu o celular e os códigos de recuperação). A conta passa a entrar só com a senha, as sessões acabam e a pessoa recebe um e-mail."
        confirm="Desativar"
        danger
        reason
        onClose={() => setDialog(null)}
        onConfirm={async (reason) => {
          setData(await api.post<UserDetail>(`/users/${id}/reset-mfa`, { reason }));
          show("Verificação em duas etapas desativada.");
        }}
      />
      <ConfirmDialog
        open={dialog === "social-off"}
        title="Desativar o login com Google e Apple?"
        text="Para quando a própria pessoa pede. As contas Google e Apple são desvinculadas, as sessões acabam e a pessoa recebe um e-mail; o login com e-mail e senha continua. Só o suporte reativa."
        confirm="Desativar"
        danger
        reason
        onClose={() => setDialog(null)}
        onConfirm={async (reason) => {
          setData(await api.post<UserDetail>(`/users/${id}/disable-social-login`, { reason }));
          show("Login com Google e Apple desativado.");
        }}
      />
      <ConfirmDialog
        open={dialog === "social-on"}
        title="Reativar o login com Google e Apple?"
        text="A pessoa volta a poder vincular as contas e entrar com elas; ela recebe um e-mail."
        confirm="Reativar"
        reason
        onClose={() => setDialog(null)}
        onConfirm={async (reason) => {
          setData(await api.post<UserDetail>(`/users/${id}/enable-social-login`, { reason }));
          show("Login com Google e Apple reativado.");
        }}
      />
      {toast}
    </>
  );
};
