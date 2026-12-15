import { useState, type FormEvent } from "react";

import { AddOutlined, EditOutlined, StarRounded } from "@mui/icons-material";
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
  IconButton,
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
  Tooltip,
} from "@mui/material";

import { api } from "../api";
import { errorMessage, useToast } from "../components/common";
import { PageHeader } from "../components/Layout";
import { formatInteger, formatMoney, limitText } from "../format";
import { useLoad } from "../useLoad";

export interface Plan {
  id: string;
  code: string;
  name: string;
  description: string | null;
  price: string;
  maxUsers: number | null;
  maxStores: number | null;
  maxFiscalDocuments: number | null;
  active: boolean;
  public: boolean;
  isDefault: boolean;
  sortOrder: number;
  companies?: number;
}

/** The plans of the SaaS: prices and limits; one is the plan of the signup. */
export const PlanList = () => {
  const { data, error, loading, reload } = useLoad(() => api.get<Plan[]>("/plans"), []);
  const [editing, setEditing] = useState<Plan | "new" | null>(null);
  const { show, toast } = useToast();

  return (
    <>
      <PageHeader
        title="Planos"
        subtitle="Preços e limites; um novo preço vale a partir da próxima fatura de cada empresa"
        actions={
          <Button variant="contained" startIcon={<AddOutlined />} onClick={() => setEditing("new")}>
            Novo plano
          </Button>
        }
      />
      {loading && !data && <LinearProgress />}
      {error && <Alert severity="error">{error}</Alert>}
      {data && (
        <Card>
          <TableContainer>
            <Table>
              <TableHead>
                <TableRow>
                  <TableCell>Plano</TableCell>
                  <TableCell align="right">Preço mensal</TableCell>
                  <TableCell align="right">Usuários</TableCell>
                  <TableCell align="right">Lojas</TableCell>
                  <TableCell align="right">Notas/mês</TableCell>
                  <TableCell align="right">Empresas</TableCell>
                  <TableCell>Situação</TableCell>
                  <TableCell width={56} />
                </TableRow>
              </TableHead>
              <TableBody>
                {data.map((plan) => (
                  <TableRow key={plan.id} hover sx={{ opacity: plan.active ? 1 : 0.6 }}>
                    <TableCell>
                      <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
                        <b>{plan.name}</b>
                        {plan.isDefault && (
                          <Tooltip title="O plano do cadastro (teste grátis)">
                            <StarRounded fontSize="small" color="warning" />
                          </Tooltip>
                        )}
                      </Box>
                      <Box sx={{ color: "text.secondary", fontSize: 13 }}>
                        {plan.code}
                        {plan.description ? ` · ${plan.description}` : ""}
                      </Box>
                    </TableCell>
                    <TableCell align="right">{formatMoney(plan.price)}</TableCell>
                    <TableCell align="right">{limitText(plan.maxUsers)}</TableCell>
                    <TableCell align="right">{limitText(plan.maxStores)}</TableCell>
                    <TableCell align="right">{limitText(plan.maxFiscalDocuments)}</TableCell>
                    <TableCell align="right">{formatInteger(plan.companies)}</TableCell>
                    <TableCell>
                      <Box sx={{ display: "flex", gap: 0.5, flexWrap: "wrap" }}>
                        <Chip size="small" variant="outlined" color={plan.active ? "success" : "default"} label={plan.active ? "Ativo" : "Inativo"} />
                        {!plan.public && <Chip size="small" variant="outlined" label="Privado" />}
                      </Box>
                    </TableCell>
                    <TableCell>
                      <IconButton size="small" aria-label="Editar" onClick={() => setEditing(plan)}>
                        <EditOutlined fontSize="small" />
                      </IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        </Card>
      )}
      {editing && (
        <PlanDialog
          plan={editing === "new" ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={() => {
            setEditing(null);
            show("Plano salvo.");
            reload();
          }}
        />
      )}
      {toast}
    </>
  );
};

const limitInput = (value: number | null) => (value === null ? "" : String(value));
const limitValue = (text: string) => (text.trim() === "" ? null : Number(text));

const PlanDialog = ({ plan, onClose, onSaved }: { plan: Plan | null; onClose: () => void; onSaved: () => void }) => {
  const [form, setForm] = useState({
    code: plan?.code ?? "",
    name: plan?.name ?? "",
    description: plan?.description ?? "",
    price: plan ? plan.price.replace(".", ",") : "",
    maxUsers: limitInput(plan?.maxUsers ?? null),
    maxStores: limitInput(plan?.maxStores ?? null),
    maxFiscalDocuments: limitInput(plan?.maxFiscalDocuments ?? null),
    sortOrder: String(plan?.sortOrder ?? 0),
    active: plan?.active ?? true,
    public: plan?.public ?? true,
    isDefault: plan?.isDefault ?? false,
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const text = (field: keyof typeof form) => (e: React.ChangeEvent<HTMLInputElement>) => setForm((f) => ({ ...f, [field]: e.target.value }));
  const flag = (field: "active" | "public" | "isDefault") => (_: unknown, checked: boolean) => setForm((f) => ({ ...f, [field]: checked }));

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    const body = {
      code: form.code.trim(),
      name: form.name.trim(),
      description: form.description.trim() || null,
      price: form.price.replace(/\./g, "").replace(",", ".").trim(),
      maxUsers: limitValue(form.maxUsers),
      maxStores: limitValue(form.maxStores),
      maxFiscalDocuments: limitValue(form.maxFiscalDocuments),
      sortOrder: Number(form.sortOrder) || 0,
      active: form.active,
      public: form.public,
      isDefault: form.isDefault,
    };
    try {
      if (plan) await api.put(`/plans/${plan.id}`, body);
      else await api.post("/plans", body);
      onSaved();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="sm">
      <form onSubmit={submit}>
        <DialogTitle>{plan ? `Editar ${plan.name}` : "Novo plano"}</DialogTitle>
        <DialogContent>
          {error && <Alert severity="error" sx={{ mb: 1 }}>{error}</Alert>}
          <Box sx={{ display: "grid", gap: 2, gridTemplateColumns: { xs: "1fr", sm: "1fr 1fr" }, mt: 1 }}>
            <TextField label="Nome" required value={form.name} onChange={text("name")} autoFocus />
            <TextField label="Código" required value={form.code} onChange={text("code")} helperText="minúsculas, números, - e _" />
            <TextField label="Descrição" value={form.description} onChange={text("description")} sx={{ gridColumn: { sm: "span 2" } }} />
            <TextField
              label="Preço mensal"
              required
              value={form.price}
              onChange={text("price")}
              slotProps={{
                htmlInput: { inputMode: "decimal" },
                input: { startAdornment: <InputAdornment position="start">R$</InputAdornment> },
              }}
            />
            <TextField label="Ordem" type="number" value={form.sortOrder} onChange={text("sortOrder")} />
            <TextField label="Máximo de usuários" type="number" value={form.maxUsers} onChange={text("maxUsers")} helperText="Vazio: sem limite" />
            <TextField label="Máximo de lojas" type="number" value={form.maxStores} onChange={text("maxStores")} helperText="Vazio: sem limite" />
            <TextField
              label="Notas fiscais por mês"
              type="number"
              value={form.maxFiscalDocuments}
              onChange={text("maxFiscalDocuments")}
              helperText="NF-e, NFS-e, cartas de correção e inutilizações. Vazio: sem limite"
            />
          </Box>
          <Box sx={{ display: "flex", flexDirection: "column", mt: 1 }}>
            <FormControlLabel control={<Switch checked={form.active} onChange={flag("active")} />} label="Ativo (pode ser escolhido)" />
            <FormControlLabel control={<Switch checked={form.public} onChange={flag("public")} />} label="Público (aparece para o dono escolher)" />
            <FormControlLabel control={<Switch checked={form.isDefault} onChange={flag("isDefault")} />} label="Padrão (o plano do cadastro, com o teste grátis)" />
          </Box>
        </DialogContent>
        <DialogActions>
          <Button onClick={onClose} disabled={busy}>
            Cancelar
          </Button>
          <Button type="submit" variant="contained" disabled={busy}>
            Salvar
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
};
