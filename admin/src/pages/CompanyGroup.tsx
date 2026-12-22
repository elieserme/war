import { useState, type FormEvent } from "react";
import { Link } from "react-router-dom";
import {
  Alert, Box, Button, Chip, Dialog, DialogActions, DialogContent, DialogTitle,
  LinearProgress, MenuItem, Stack, TextField, Typography,
} from "@mui/material";
import { api, ApiError } from "../api";
import { errorMessage, Section, StatusChip } from "../components/common";
import { formatCnpj } from "../format";
import { useLoad } from "../useLoad";

type Entry = { id: string; legalName: string; tradeName: string; billing: boolean; status: string };
type Group = { canCreate: boolean; companies: Entry[] };

export function CompanyGroup({ id, refresh }: { id: string; refresh: () => void }) {
  const path = `/companies/${id}/group`;
  const { data, error, loading, reload } = useLoad(async (signal) => {
    try {
      return await api.get<Group>(path, signal);
    } catch (e) {
      if (e instanceof ApiError && e.problem.status === 404) return null;
      throw e;
    }
  }, [id]);
  const [open, setOpen] = useState(false);
  const [saving, setSaving] = useState(false);
  const [failure, setFailure] = useState("");
  const [created, setCreated] = useState("");
  const billing = data?.companies.find((item) => item.billing);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || !data?.canCreate) return;
    const form = new FormData(event.currentTarget);
    const field = (key: string) => String(form.get(key) ?? "").trim();
    const cnpj = field("cnpj").replace(/[./\s-]/g, "").toUpperCase();
    const legalName = field("legalName");
    const tradeName = field("tradeName");
    if (!/^[A-Z0-9]{12}\d{2}$/.test(cnpj) || !legalName || !tradeName) {
      setFailure("Confira o CNPJ, a razão social e o nome fantasia.");
      return;
    }
    setSaving(true);
    setFailure("");
    try {
      await api.post(path, { cnpj, legalName, tradeName, taxRegime: field("taxRegime") });
      setCreated(cnpj);
      setOpen(false);
      reload();
      refresh();
    } catch (e) {
      setFailure(errorMessage(e));
    } finally {
      setSaving(false);
    }
  }

  if (data === null) return null;
  return (
    <Section title="Empresas da assinatura" action={data?.canCreate && (
      <Button variant="contained" onClick={() => { setFailure(""); setOpen(true); }}>Nova empresa</Button>
    )}>
      {loading && <LinearProgress />}
      {error && <Alert severity="error" action={<Button onClick={reload}>Atualizar</Button>}>{error}</Alert>}
      {created && <Alert severity="success" onClose={() => setCreated("")}>CNPJ {formatCnpj(created)} cadastrado.</Alert>}
      {data?.companies.map((item) => (
        <Stack direction={{ xs: "column", sm: "row" }} key={item.id}
          sx={{ gap: 1, alignItems: { sm: "center" }, py: 1.5, borderBottom: 1, borderColor: "divider" }}>
          <Box sx={{ flex: 1 }}>
            <Typography sx={{ fontWeight: 600 }}>{item.tradeName}</Typography>
            <Typography variant="body2" color="text.secondary">{formatCnpj(item.id)} · {item.legalName}</Typography>
          </Box>
          {item.billing && <Chip label="Titular" size="small" color="primary" variant="outlined" />}
          <StatusChip status={item.status} />
          {item.id !== id && <Button component={Link} to={`/companies/${item.id}`}>Gerenciar</Button>}
        </Stack>
      ))}
      {billing && billing.id !== id && <Typography variant="body2" sx={{ mt: 2 }}>
        Para cadastrar outra empresa, abra a titular {billing.tradeName}.
      </Typography>}
      <Dialog open={open} fullWidth maxWidth="sm" onClose={() => { if (!saving) setOpen(false); }}>
        <form onSubmit={save}>
          <DialogTitle>Nova empresa</DialogTitle>
          <DialogContent>
            <Stack spacing={2} sx={{ pt: 1 }}>
              <Alert severity="info">A nova loja usará uma vaga da assinatura de {billing?.tradeName} ({formatCnpj(id)}).
                O proprietário da titular receberá acesso.</Alert>
              {failure && <Alert severity="error">{failure}</Alert>}
              <TextField autoFocus required name="cnpj" label="CNPJ" slotProps={{ htmlInput: { maxLength: 18 } }} />
              <TextField required name="legalName" label="Razão social" slotProps={{ htmlInput: { maxLength: 255 } }} />
              <TextField required name="tradeName" label="Nome fantasia" slotProps={{ htmlInput: { maxLength: 255 } }} />
              <TextField select name="taxRegime" label="Regime tributário" defaultValue="simples_nacional">
                <MenuItem value="simples_nacional">Simples Nacional</MenuItem>
                <MenuItem value="mei">MEI</MenuItem>
                <MenuItem value="simples_excesso">Simples Nacional (excesso de sublimite)</MenuItem>
                <MenuItem value="lucro_presumido">Lucro presumido</MenuItem>
                <MenuItem value="lucro_real">Lucro real</MenuItem>
              </TextField>
            </Stack>
          </DialogContent>
          <DialogActions>
            <Button disabled={saving} onClick={() => setOpen(false)}>Cancelar</Button>
            <Button type="submit" disabled={saving} variant="contained">{saving ? "Salvando…" : "Cadastrar empresa"}</Button>
          </DialogActions>
        </form>
      </Dialog>
    </Section>
  );
}
