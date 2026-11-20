import { useState } from "react";
import { Link as RouterLink } from "react-router-dom";

import { Alert, Box, Card, Link, MenuItem, TextField } from "@mui/material";
import { DataGrid, type GridColDef, type GridPaginationModel } from "@mui/x-data-grid";

import { type Account, api } from "../api";
import { PageHeader } from "../components/Layout";
import { ACTION_LABEL, formatDateTime } from "../format";
import { useLoad } from "../useLoad";

interface AuditEntry {
  id: string;
  accountId: string | null;
  accountName: string | null;
  accountEmail: string | null;
  action: string;
  targetType: string | null;
  targetId: string | null;
  data: Record<string, unknown>;
  ip: string | null;
  createdAt: string;
}

const TARGET: Record<string, { label: string; path?: string }> = {
  company: { label: "Empresa", path: "/companies/" },
  user: { label: "Conta", path: "/users/" },
  account: { label: "Operador" },
  plan: { label: "Plano" },
  invoice: { label: "Fatura", path: "/invoices?open=" },
  support_ticket: { label: "Chamado", path: "/support/" },
};

const columns: GridColDef<AuditEntry>[] = [
  { field: "createdAt", headerName: "Quando", width: 150, sortable: false, valueFormatter: (value) => formatDateTime(value) },
  { field: "accountName", headerName: "Quem", flex: 1, minWidth: 160, sortable: false, valueFormatter: (value) => value ?? "Sistema" },
  { field: "action", headerName: "O quê", flex: 1, minWidth: 180, sortable: false, valueFormatter: (value: string) => ACTION_LABEL[value] ?? value },
  {
    field: "targetId",
    headerName: "Alvo",
    flex: 1,
    minWidth: 200,
    sortable: false,
    renderCell: ({ row }) => {
      if (!row.targetType || !row.targetId) return "—";
      const target = TARGET[row.targetType] ?? { label: row.targetType };
      const text = `${target.label} ${row.targetId}`;
      return target.path ? (
        <Link component={RouterLink} to={target.path + row.targetId} onClick={(e) => e.stopPropagation()}>
          {text}
        </Link>
      ) : (
        text
      );
    },
  },
  {
    field: "data",
    headerName: "Detalhes",
    flex: 1,
    minWidth: 180,
    sortable: false,
    valueFormatter: (value: Record<string, unknown>) =>
      value?.reason
        ? String(value.reason)
        : value?.from && value?.to
          ? `${value.from} → ${value.to}`
          : Object.values(value ?? {})
              .map((v) => (typeof v === "string" && /^\d{4}-\d{2}-\d{2}T/.test(v) ? formatDateTime(v) : String(v)))
              .join(" · "),
  },
  { field: "ip", headerName: "IP", width: 130, sortable: false },
];

/** What every account of the platform did, the newest first. */
export const AuditList = () => {
  const [accountId, setAccountId] = useState("");
  const [targetType, setTargetType] = useState("");
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 50 });
  const accounts = useLoad(() => api.get<Account[]>("/accounts"), []);
  const { data, error, loading } = useLoad(
    () => api.page<AuditEntry>("/audit", { accountId, targetType, page: paging.page, size: paging.pageSize }),
    [accountId, targetType, paging.page, paging.pageSize],
  );
  const reset = () => setPaging((p) => ({ ...p, page: 0 }));

  return (
    <>
      <PageHeader title="Auditoria" subtitle="Cada ação dos operadores, com quem, quando e de onde" />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap" }}>
        <TextField
          select
          label="Operador"
          value={accountId}
          onChange={(e) => {
            setAccountId(e.target.value);
            reset();
          }}
          sx={{ minWidth: 220 }}
        >
          <MenuItem value="">Todos</MenuItem>
          {accounts.data?.map((a) => (
            <MenuItem key={a.id} value={a.id}>
              {a.name}
            </MenuItem>
          ))}
        </TextField>
        <TextField
          select
          label="Alvo"
          value={targetType}
          onChange={(e) => {
            setTargetType(e.target.value);
            reset();
          }}
          sx={{ minWidth: 180 }}
        >
          <MenuItem value="">Todos</MenuItem>
          <MenuItem value="company">Empresas</MenuItem>
          <MenuItem value="user">Contas de usuário</MenuItem>
          <MenuItem value="account">Operadores</MenuItem>
          <MenuItem value="plan">Planos</MenuItem>
          <MenuItem value="invoice">Faturas</MenuItem>
          <MenuItem value="support_ticket">Chamados</MenuItem>
        </TextField>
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
          pageSizeOptions={[50, 100]}
          disableColumnMenu
          disableRowSelectionOnClick
          sx={{ border: 0 }}
        />
      </Card>
    </>
  );
};
