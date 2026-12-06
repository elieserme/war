import { useState } from "react";
import { Link as RouterLink, useSearchParams } from "react-router-dom";

import { EventOutlined, PaidOutlined, ReceiptOutlined, ReplayOutlined, SearchOutlined } from "@mui/icons-material";
import {
  Alert,
  Box,
  Button,
  Chip,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  InputAdornment,
  LinearProgress,
  Link,
  MenuItem,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  TextField,
} from "@mui/material";
import { DataGrid, type GridColDef, type GridPaginationModel } from "@mui/x-data-grid";

import { api } from "../api";
import { errorMessage, Field, FieldGrid, useToast } from "../components/common";
import { endOfDay, FormDialog, moneyInput } from "../components/FormDialog";
import { PageHeader } from "../components/Layout";
import { ServerDataGrid } from "../components/ServerDataGrid";
import { formatDate, formatDateTime, formatInteger, formatMoney, formatPeriod, INVOICE_STATUS, paymentMethod } from "../format";
import { useDebounced, useLoad } from "../useLoad";
import { DocumentDialog, NFSeChip } from "./Fiscal";

export interface Invoice {
  id: string;
  number: number;
  companyId: string;
  companyName: string;
  plan: { id: string; name: string };
  periodStart: string;
  periodEnd: string;
  amount: string;
  discount: string;
  creditApplied: string;
  total: string;
  refunded: string;
  refundable: string;
  paidAmount: string | null;
  status: string;
  dueAt: string;
  paidAt: string | null;
  paymentMethod: string | null;
  paymentId: string | null;
  note: string | null;
  createdAt: string;
  /** The latest NFS-e of the invoice, issued by decisao.net (docs/11 §8) */
  nfse: { id: string; status: string; number: string | null; environment: string } | null;
}

interface InvoiceDetail extends Invoice {
  refunds: { id: string; amount: string; reason: string; mercadoPagoRefundId: string | null; by: string | null; createdAt: string }[];
}

/** The status of the invoice, "Vencida" for one open past its due date. */
export const InvoiceStatusChip = ({ invoice }: { invoice: Pick<Invoice, "status" | "dueAt" | "refunded"> }) => {
  const overdue = invoice.status === "open" && new Date(invoice.dueAt) < new Date();
  const status = overdue ? "overdue" : invoice.status;
  const known = INVOICE_STATUS[status] ?? { label: status, color: "default" as const };
  const partial = invoice.status === "paid" && Number(invoice.refunded) > 0;
  return <Chip size="small" variant="outlined" label={partial ? "Reembolso parcial" : known.label} color={partial ? "warning" : known.color} />;
};

const columns = (withCompany: boolean): GridColDef<Invoice>[] => [
  { field: "number", headerName: "Nº", width: 80, sortable: false },
  ...(withCompany
    ? [
        {
          field: "companyName",
          headerName: "Empresa",
          flex: 1.3,
          minWidth: 180,
          sortable: false,
          renderCell: ({ row }) => (
            <Link component={RouterLink} to={`/companies/${row.companyId}`} onClick={(e) => e.stopPropagation()}>
              {row.companyName}
            </Link>
          ),
        } satisfies GridColDef<Invoice>,
      ]
    : []),
  { field: "plan", headerName: "Plano", width: 130, sortable: false, valueGetter: (_, row) => row.plan.name },
  { field: "periodStart", headerName: "Período", width: 190, sortable: false, valueGetter: (_, row) => formatPeriod(row.periodStart, row.periodEnd) },
  { field: "dueAt", headerName: "Vencimento", width: 110, sortable: false, valueFormatter: (value) => formatDate(value) },
  { field: "total", headerName: "Total", width: 110, type: "number", sortable: false, valueFormatter: (value) => formatMoney(value) },
  { field: "status", headerName: "Situação", width: 150, sortable: false, renderCell: ({ row }) => <InvoiceStatusChip invoice={row} /> },
  { field: "paidAt", headerName: "Paga em", width: 140, sortable: false, valueFormatter: (value) => formatDateTime(value) },
  { field: "paymentMethod", headerName: "Forma", width: 140, sortable: false, valueFormatter: (value) => paymentMethod(value) },
];

/** The invoices of a list (a company), with the dialog of one. */
export const InvoiceTable = ({ invoices, withCompany = false, onChanged }: { invoices: Invoice[]; withCompany?: boolean; onChanged?: () => void }) => {
  const [open, setOpen] = useState<string | null>(null);
  return (
    <>
      <DataGrid
        autoHeight
        rows={invoices}
        columns={columns(withCompany)}
        hideFooter={invoices.length <= 25}
        disableColumnMenu
        disableRowSelectionOnClick
        onRowClick={({ row }) => setOpen(row.id)}
        localeText={{ noRowsLabel: "Nenhuma fatura" }}
        sx={{ border: 0, "& .MuiDataGrid-row": { cursor: "pointer" } }}
      />
      {open && <InvoiceDialog id={open} onClose={() => setOpen(null)} onChanged={onChanged} />}
    </>
  );
};

/** Every invoice of the SaaS, the newest first, with a search and the status. */
export const InvoiceList = () => {
  const [params, setParams] = useSearchParams();
  const [q, setQ] = useState("");
  const debouncedQ = useDebounced(q);
  const [status, setStatus] = useState("");
  const [paging, setPaging] = useState<GridPaginationModel>({ page: 0, pageSize: 25 });
  const { data, error, loading, reload } = useLoad(
    (signal) => api.page<Invoice>("/invoices", { q: debouncedQ, status, page: paging.page, size: paging.pageSize }, signal),
    [debouncedQ, status, paging.page, paging.pageSize],
  );
  const rawOpen = params.get("open");
  const open = rawOpen && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(rawOpen) ? rawOpen : null;

  return (
    <>
      <PageHeader title="Faturas" subtitle={data ? `${formatInteger(data.total)} faturas` : " "} />
      <Box sx={{ display: "flex", gap: 2, mb: 2, flexWrap: "wrap" }}>
        <TextField
          placeholder="Empresa, CNPJ ou número"
          value={q}
          onChange={(e) => {
            setQ(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 280, flexGrow: { xs: 1, sm: 0 } }}
          InputProps={{ startAdornment: <InputAdornment position="start"><SearchOutlined fontSize="small" /></InputAdornment> }}
        />
        <TextField
          select
          label="Situação"
          value={status}
          onChange={(e) => {
            setStatus(e.target.value);
            setPaging((p) => ({ ...p, page: 0 }));
          }}
          sx={{ minWidth: 180 }}
        >
          <MenuItem value="">Todas</MenuItem>
          {Object.entries(INVOICE_STATUS).map(([value, { label }]) => (
            <MenuItem key={value} value={value}>
              {label}
            </MenuItem>
          ))}
        </TextField>
      </Box>
      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
      <ServerDataGrid
        rows={data?.items ?? []}
        columns={columns(true)}
        total={data?.total ?? 0}
        loading={loading}
        paging={paging}
        onPagingChange={setPaging}
        onRowSelect={(row) => setParams({ open: row.id })}
        localeText={{ noRowsLabel: "Nenhuma fatura" }}
      />
      {open && <InvoiceDialog id={open} onClose={() => setParams({})} onChanged={reload} />}
    </>
  );
};

/** One invoice: its values, refunds, and what the operator does with it. */
export const InvoiceDialog = ({ id, onClose, onChanged }: { id: string; onClose: () => void; onChanged?: () => void }) => {
  const safeId = encodeURIComponent(id);
  const { data, setData, error, loading } = useLoad(() => api.get<InvoiceDetail>(`/invoices/${safeId}`), [safeId]);
  const [action, setAction] = useState<"refund" | "paid" | "due" | null>(null);
  const [nfse, setNfse] = useState(false);
  const [issueError, setIssueError] = useState<string | null>(null);
  const { show, toast } = useToast();
  const done = (message: string) => (detail: unknown) => {
    setData(detail as InvoiceDetail);
    setAction(null);
    show(message);
    onChanged?.();
  };
  const today = new Date();
  const inAWeek = new Date(today.getTime() + 7 * 86400000).toISOString().slice(0, 10);

  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="md">
      <DialogTitle>{data ? `Fatura ${data.number} · ${data.companyName}` : "Fatura"}</DialogTitle>
      <DialogContent>
        {loading && !data && <LinearProgress />}
        {error && <Alert severity="error">{error}</Alert>}
        {issueError && <Alert severity="error" sx={{ mb: 2 }}>{issueError}</Alert>}
        {data && (
          <>
            <FieldGrid>
              <Field label="Situação"><InvoiceStatusChip invoice={data} /></Field>
              <Field label="Plano">{data.plan.name}</Field>
              <Field label="Período">{formatPeriod(data.periodStart, data.periodEnd)}</Field>
              <Field label="Vencimento">{formatDateTime(data.dueAt)}</Field>
              <Field label="Valor do plano">{formatMoney(data.amount)}</Field>
              <Field label="Desconto">{formatMoney(data.discount)}</Field>
              <Field label="Créditos">{formatMoney(data.creditApplied)}</Field>
              <Field label="Total">
                <b>{formatMoney(data.total)}</b>
              </Field>
              <Field label="Paga em">{formatDateTime(data.paidAt)}</Field>
              <Field label="Forma">{paymentMethod(data.paymentMethod)}</Field>
              <Field label="Valor pago">{formatMoney(data.paidAmount)}</Field>
              <Field label="Pagamento no Mercado Pago">{data.paymentId ?? "—"}</Field>
              <Field label="Reembolsado">{formatMoney(data.refunded)}</Field>
              {data.note && <Field label="Nota">{data.note}</Field>}
              <Field label="NFS-e">
                {data.nfse ? (
                  <Link component="button" type="button" onClick={() => setNfse(true)} sx={{ display: "inline-flex", gap: 1, alignItems: "center" }}>
                    <NFSeChip status={data.nfse.status} /> {data.nfse.number ?? ""}
                  </Link>
                ) : (
                  "—"
                )}
              </Field>
            </FieldGrid>
            {data.refunds.length > 0 && (
              <Table size="small" sx={{ mt: 2 }}>
                <TableHead>
                  <TableRow>
                    <TableCell>Reembolso</TableCell>
                    <TableCell align="right">Valor</TableCell>
                    <TableCell>Motivo</TableCell>
                    <TableCell>Quem</TableCell>
                    <TableCell>Mercado Pago</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {data.refunds.map((r) => (
                    <TableRow key={r.id}>
                      <TableCell>{formatDateTime(r.createdAt)}</TableCell>
                      <TableCell align="right">{formatMoney(r.amount)}</TableCell>
                      <TableCell>{r.reason}</TableCell>
                      <TableCell>{r.by ?? "Mercado Pago"}</TableCell>
                      <TableCell>{r.mercadoPagoRefundId ?? "—"}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
          </>
        )}
      </DialogContent>
      <DialogActions sx={{ flexWrap: "wrap", gap: 1 }}>
        {data?.status === "open" && (
          <>
            <Button startIcon={<EventOutlined />} onClick={() => setAction("due")}>
              Novo vencimento
            </Button>
            <Button startIcon={<PaidOutlined />} onClick={() => setAction("paid")}>
              Baixa manual
            </Button>
          </>
        )}
        {data?.status === "paid" && Number(data.paidAmount ?? data.total) > 0 && (!data.nfse || ["rejected", "error", "cancelled"].includes(data.nfse.status)) && (
          <Button
            startIcon={<ReceiptOutlined />}
            onClick={async () => {
              setIssueError(null);
              try {
                await api.post(`/invoices/${safeId}/nfse`);
                setData(await api.get<InvoiceDetail>(`/invoices/${safeId}`));
                show("NFS-e enviada à prefeitura.");
              } catch (e) {
                setIssueError(errorMessage(e));
              }
            }}
          >
            Emitir NFS-e
          </Button>
        )}
        {data && Number(data.refundable) > 0 && (
          <Button color="error" startIcon={<ReplayOutlined />} onClick={() => setAction("refund")}>
            Reembolsar
          </Button>
        )}
        <Box sx={{ flexGrow: 1 }} />
        <Button onClick={onClose}>Fechar</Button>
      </DialogActions>
      {data && action === "refund" && (
        <FormDialog
          title="Reembolsar a fatura"
          text={
            data.paymentId && data.paymentMethod !== "manual"
              ? `O valor volta ao cliente pelo Mercado Pago. Até ${formatMoney(data.refundable)}.`
              : `Paga fora do Mercado Pago: devolva o valor por fora; aqui só fica registrado. Até ${formatMoney(data.refundable)}.`
          }
          fields={[
            { name: "amount", label: "Valor", type: "money", helper: "Vazio: tudo o que resta", initial: data.refundable.replace(".", ",") },
            { name: "reason", label: "Motivo", type: "multiline", required: true },
          ]}
          confirm="Reembolsar"
          danger
          onClose={() => setAction(null)}
          onSubmit={async (v) => done("Reembolso registrado.")(await api.post(`/invoices/${safeId}/refund`, { amount: moneyInput(v.amount) || null, reason: v.reason }))}
        />
      )}
      {data && action === "paid" && (
        <FormDialog
          title="Baixa manual"
          text={`A fatura de ${formatMoney(data.total)} foi paga fora do Mercado Pago. A empresa volta ao normal.`}
          fields={[{ name: "note", label: "Como foi pago", type: "multiline", required: true, helper: "Ex.: Pix na conta, comprovante 123" }]}
          confirm="Dar baixa"
          onClose={() => setAction(null)}
          onSubmit={async (v) => done("Fatura paga.")(await api.post(`/invoices/${safeId}/mark-paid`, { note: v.note }))}
        />
      )}
      {data && action === "due" && (
        <FormDialog
          title="Novo vencimento"
          text="O vencimento vai até o fim do dia escolhido; uma empresa vencida ou somente leitura por esta fatura volta ao normal."
          fields={[{ name: "date", label: "Vence em", type: "date", required: true, initial: inAWeek }]}
          confirm="Alterar"
          onClose={() => setAction(null)}
          onSubmit={async (v) => done("Vencimento alterado.")(await api.post(`/invoices/${safeId}/due-date`, { dueAt: endOfDay(v.date) }))}
        />
      )}
      {data?.nfse && nfse && (
        <DocumentDialog
          id={data.nfse.id}
          onClose={() => setNfse(false)}
          onChanged={async () => setData(await api.get<InvoiceDetail>(`/invoices/${safeId}`))}
        />
      )}
      {toast}
    </Dialog>
  );
};
