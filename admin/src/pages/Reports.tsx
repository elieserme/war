import { useState } from "react";
import { useSearchParams } from "react-router-dom";

import { DownloadOutlined } from "@mui/icons-material";
import {
  Alert,
  Box,
  Button,
  Card,
  LinearProgress,
  MenuItem,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableFooter,
  TableHead,
  TableRow,
  TextField,
} from "@mui/material";

import { api, download } from "../api";
import { errorMessage } from "../components/common";
import { PageHeader } from "../components/Layout";
import { formatDate, formatDateTime, formatInteger, formatMoney } from "../format";
import { useLoad } from "../useLoad";

type Kind = "text" | "money" | "integer" | "percent" | "date" | "instant" | "month";

interface Report {
  name: string;
  title: string;
  from: string | null;
  to: string | null;
  columns: { key: string; label: string; type: Kind }[];
  rows: Record<string, unknown>[];
  totals: Record<string, unknown> | null;
}

/** The reports of the platform; the ranged ones take the months from and to. */
const REPORTS: { name: string; label: string; ranged: boolean }[] = [
  { name: "revenue", label: "Receita por mês", ranged: true },
  { name: "mrr", label: "MRR por mês", ranged: true },
  { name: "plans", label: "Por plano", ranged: true },
  { name: "partners", label: "Por parceiro", ranged: true },
  { name: "overdue", label: "Inadimplência", ranged: false },
  { name: "cancellations", label: "Cancelamentos", ranged: true },
];

const STATUS_LABEL: Record<string, string> = {
  trialing: "Em teste",
  active: "Ativa",
  past_due: "Vencida",
  read_only: "Só leitura",
  canceled: "Cancelada",
};

const monthsAgo = (n: number) => {
  const d = new Date();
  d.setDate(1);
  d.setMonth(d.getMonth() - n);
  return d.toLocaleDateString("sv-SE").slice(0, 7);
};

export const cell = (type: Kind, value: unknown, key?: string): string => {
  if (value === null || value === undefined || value === "") return "—";
  switch (type) {
    case "money":
      return formatMoney(value);
    case "integer":
      return formatInteger(value);
    case "percent":
      return `${Number(value).toLocaleString("pt-BR")}%`;
    case "date":
      return formatDate(String(value));
    case "instant":
      return formatDateTime(String(value));
    case "month": {
      const text = String(value);
      return text.length === 7 ? `${text.slice(5)}/${text.slice(0, 4)}` : text;
    }
  }
  return key === "subscriptionStatus" ? (STATUS_LABEL[String(value)] ?? String(value)) : String(value);
};

const numeric = (type: Kind) => type === "money" || type === "integer" || type === "percent";

/** The reports of the platform, on screen and as CSV (10 §4.2). */
export const Reports = () => {
  const [params, setParams] = useSearchParams();
  const name = REPORTS.some((r) => r.name === params.get("name")) ? params.get("name")! : "revenue";
  const ranged = REPORTS.find((r) => r.name === name)!.ranged;
  const [from, setFrom] = useState(monthsAgo(11));
  const [to, setTo] = useState(monthsAgo(0));
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const query = ranged ? `?from=${from}&to=${to}` : "";
  const { data, error, loading } = useLoad((signal) => api.get<Report>(`/reports/${name}${query}`, signal), [name, query]);
  const exportCsv = async () => {
    setBusy(true);
    setFailure(null);
    try {
      const sep = query ? "&" : "?";
      await download(`/reports/${name}${query}${sep}format=csv`, `plataforma-${name}.csv`);
    } catch (e) {
      setFailure(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <>
      <PageHeader
        title="Relatórios"
        subtitle={data?.title ?? " "}
        actions={
          <Button variant="outlined" startIcon={<DownloadOutlined />} disabled={busy || !data} onClick={() => void exportCsv()}>
            Exportar CSV
          </Button>
        }
      />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap" }}>
        <TextField select label="Relatório" value={name} onChange={(e) => setParams({ name: e.target.value })} sx={{ minWidth: 220 }}>
          {REPORTS.map((r) => (
            <MenuItem key={r.name} value={r.name}>{r.label}</MenuItem>
          ))}
        </TextField>
        {ranged && (
          <>
            <TextField type="month" label="De" value={from} onChange={(e) => e.target.value && setFrom(e.target.value)} slotProps={{ inputLabel: { shrink: true } }} />
            <TextField type="month" label="Até" value={to} onChange={(e) => e.target.value && setTo(e.target.value)} slotProps={{ inputLabel: { shrink: true } }} />
          </>
        )}
      </Box>
      {loading && <LinearProgress sx={{ mb: 2 }} />}
      {(error || failure) && <Alert severity="error" sx={{ mb: 2 }}>{error ?? failure}</Alert>}
      {data && (
        <Card variant="outlined">
          {data.rows.length === 0 ? (
            <Box sx={{ p: 3, color: "text.secondary" }}>Nada no período.</Box>
          ) : (
            <TableContainer>
              <Table size="small">
                <TableHead>
                  <TableRow>
                    {data.columns.map((c) => (
                      <TableCell key={c.key} align={numeric(c.type) ? "right" : "left"} sx={{ whiteSpace: "nowrap" }}>{c.label}</TableCell>
                    ))}
                  </TableRow>
                </TableHead>
                <TableBody>
                  {data.rows.map((row, i) => (
                    <TableRow key={i} hover>
                      {data.columns.map((c) => (
                        <TableCell key={c.key} align={numeric(c.type) ? "right" : "left"} sx={{ fontVariantNumeric: "tabular-nums" }}>
                          {cell(c.type, row[c.key], c.key)}
                        </TableCell>
                      ))}
                    </TableRow>
                  ))}
                </TableBody>
                {data.totals && (
                  <TableFooter>
                    <TableRow>
                      {data.columns.map((c, i) => (
                        <TableCell key={c.key} align={numeric(c.type) ? "right" : "left"} sx={{ fontWeight: 600, color: "text.primary", fontSize: 14 }}>
                          {i === 0 ? "Total" : data.totals![c.key] === null ? "" : cell(c.type, data.totals![c.key])}
                        </TableCell>
                      ))}
                    </TableRow>
                  </TableFooter>
                )}
              </Table>
            </TableContainer>
          )}
        </Card>
      )}
    </>
  );
};
