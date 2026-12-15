import { useState, type FormEvent } from "react";

import { EventOutlined, PercentOutlined, RedeemOutlined, SwapHorizOutlined } from "@mui/icons-material";
import { Alert, Box, Button, Chip, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle, MenuItem, TextField } from "@mui/material";

import { api } from "../api";
import { errorMessage, Field, FieldGrid, Section, useToast } from "../components/common";
import { formatDate, formatDateTime, formatMoney, limitText, SUBSCRIPTION_STATUS } from "../format";
import { FormDialog, moneyInput } from "../components/FormDialog";
import { useLoad } from "../useLoad";
import type { Plan } from "./Plans";

export interface Subscription {
  status: string;
  readOnly: boolean;
  plan: Plan;
  nextPlan: Plan | null;
  trialEndsAt: string | null;
  periodStart: string | null;
  periodEnd: string | null;
  lastPaidAt: string | null;
  usage: { users: number; stores: number; fiscalDocuments: number };
  discountPercent: string | null;
  discountUntil: string | null;
  credit: string;
}

export const SubscriptionChip = ({ status }: { status: string | null }) => {
  if (!status) return <>—</>;
  const known = SUBSCRIPTION_STATUS[status] ?? { label: status, color: "default" as const };
  return <Chip size="small" variant="outlined" label={known.label} color={known.color} />;
};

const usage = (used: number, max: number | null) => `${used} de ${limitText(max).toLowerCase()}`;

/** The subscription of a company, with the change of plan and the extension of the trial. */
export const SubscriptionSection = ({
  company,
  subscription: s,
  onChanged,
}: {
  company: string;
  subscription: Subscription;
  onChanged: (company: unknown) => void;
}) => {
  const [dialog, setDialog] = useState<"plan" | "trial" | "discount" | "credit" | null>(null);
  const { show, toast } = useToast();
  const trial = s.status !== "canceled" && !s.periodEnd;
  const changed = (message: string) => (detail: unknown) => {
    setDialog(null);
    onChanged(detail);
    show(message);
  };
  const over = (used: number, max: number | null) => max !== null && used > max;

  return (
    <Section
      title="Assinatura"
      action={
        <Box sx={{ display: "flex", gap: 1 }}>
          {trial && (
            <Button size="small" startIcon={<EventOutlined />} onClick={() => setDialog("trial")}>
              Prorrogar teste
            </Button>
          )}
          <Button size="small" startIcon={<PercentOutlined />} onClick={() => setDialog("discount")}>
            Desconto
          </Button>
          <Button size="small" startIcon={<RedeemOutlined />} onClick={() => setDialog("credit")}>
            Crédito
          </Button>
          <Button size="small" startIcon={<SwapHorizOutlined />} onClick={() => setDialog("plan")}>
            Trocar plano
          </Button>
        </Box>
      }
    >
      <FieldGrid>
        <Field label="Plano">
          {s.plan.name} · {formatMoney(s.plan.price)}/mês
        </Field>
        <Field label="Situação"><SubscriptionChip status={s.status} /></Field>
        {s.trialEndsAt && <Field label="Fim do teste">{formatDateTime(s.trialEndsAt)}</Field>}
        {s.periodEnd && <Field label="Período">{`${formatDate(s.periodStart)} a ${formatDate(s.periodEnd)}`}</Field>}
        <Field label="Usuários">
          <Box component="span" sx={{ color: over(s.usage.users, s.plan.maxUsers) ? "error.main" : undefined }}>
            {usage(s.usage.users, s.plan.maxUsers)}
          </Box>
        </Field>
        <Field label="Lojas">
          <Box component="span" sx={{ color: over(s.usage.stores, s.plan.maxStores) ? "error.main" : undefined }}>
            {usage(s.usage.stores, s.plan.maxStores)}
          </Box>
        </Field>
        <Field label="Notas no mês">
          <Box component="span" sx={{ color: over(s.usage.fiscalDocuments, s.plan.maxFiscalDocuments) ? "error.main" : undefined }}>
            {usage(s.usage.fiscalDocuments, s.plan.maxFiscalDocuments)}
          </Box>
        </Field>
        <Field label="Último pagamento">{formatDateTime(s.lastPaidAt)}</Field>
        {s.nextPlan && <Field label="Troca agendada">{s.nextPlan.name} no fim do período</Field>}
        <Field label="Desconto">
          {s.discountPercent ? `${s.discountPercent.replace(".", ",")}%${s.discountUntil ? ` até ${formatDate(s.discountUntil)}` : " sempre"}` : "—"}
        </Field>
        <Field label="Créditos">{formatMoney(s.credit)}</Field>
      </FieldGrid>
      {dialog === "plan" && (
        <PlanDialog
          company={company}
          current={s.plan.id}
          onClose={() => setDialog(null)}
          onDone={(detail) => {
            setDialog(null);
            onChanged(detail);
            show("Plano trocado.");
          }}
        />
      )}
      {dialog === "trial" && (
        <TrialDialog
          company={company}
          current={s.trialEndsAt}
          onClose={() => setDialog(null)}
          onDone={(detail) => {
            setDialog(null);
            onChanged(detail);
            show("Teste prorrogado.");
          }}
        />
      )}
      {dialog === "discount" && (
        <FormDialog
          title="Desconto"
          text="Em % sobre o plano, nas faturas dos meses que começam no prazo; a fatura em aberto já muda. Vazio ou 0 tira o desconto."
          fields={[
            { name: "percent", label: "Desconto", type: "money", adornment: "%", initial: s.discountPercent?.replace(".", ",") ?? "" },
            { name: "months", label: "Por quantos meses", type: "number", helper: "Vazio: sempre" },
          ]}
          confirm="Salvar"
          onClose={() => setDialog(null)}
          onSubmit={async (v) =>
            changed("Desconto salvo.")(
              await api.put(`/companies/${company}/subscription/discount`, { percent: moneyInput(v.percent) || null, months: v.months ? Number(v.months) : null }),
            )
          }
        />
      )}
      {dialog === "credit" && (
        <FormDialog
          title="Crédito"
          text="Abatido das próximas faturas (a em aberto já muda); um crédito que cobre a fatura a paga."
          fields={[
            { name: "amount", label: "Valor", type: "money", required: true },
            { name: "reason", label: "Motivo", type: "multiline", required: true },
          ]}
          confirm="Conceder"
          onClose={() => setDialog(null)}
          onSubmit={async (v) => changed("Crédito concedido.")(await api.post(`/companies/${company}/credits`, { amount: moneyInput(v.amount), reason: v.reason }))}
        />
      )}
      {toast}
    </Section>
  );
};

const PlanDialog = ({ company, current, onClose, onDone }: { company: string; current: string; onClose: () => void; onDone: (d: unknown) => void }) => {
  const plans = useLoad(() => api.get<Plan[]>("/plans"), []);
  const [plan, setPlan] = useState(current);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    try {
      onDone(await api.post(`/companies/${company}/subscription/plan`, { planId: plan }));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="xs">
      <form onSubmit={submit}>
        <DialogTitle>Trocar o plano</DialogTitle>
        <DialogContent>
          <DialogContentText>Vale agora, mesmo que a empresa passe dos limites (ela só não cresce além deles). Uma troca agendada pelo dono é descartada.</DialogContentText>
          {error && <Alert severity="error" sx={{ mt: 2 }}>{error}</Alert>}
          <TextField select fullWidth label="Plano" value={plan} onChange={(e) => setPlan(e.target.value)} sx={{ mt: 2 }}>
            {(plans.data ?? [])
              .filter((p) => p.active)
              .map((p) => (
                <MenuItem key={p.id} value={p.id}>
                  {p.name} · {formatMoney(p.price)}
                  {p.public ? "" : " (privado)"}
                </MenuItem>
              ))}
          </TextField>
        </DialogContent>
        <DialogActions>
          <Button onClick={onClose} disabled={busy}>
            Cancelar
          </Button>
          <Button type="submit" variant="contained" disabled={busy || plan === current}>
            Trocar
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
};

/** A date of the browser's zone as the value of a date input. */
const dateInput = (value: Date) => {
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${value.getFullYear()}-${pad(value.getMonth() + 1)}-${pad(value.getDate())}`;
};

const TrialDialog = ({ company, current, onClose, onDone }: { company: string; current: string | null; onClose: () => void; onDone: (d: unknown) => void }) => {
  const base = current && new Date(current) > new Date() ? new Date(current) : new Date();
  const [date, setDate] = useState(dateInput(new Date(base.getTime() + 7 * 86400000)));
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    try {
      // The end of the chosen day, in the browser's zone
      const end = new Date(`${date}T23:59:59`);
      onDone(await api.post(`/companies/${company}/subscription/trial`, { trialEndsAt: end.toISOString() }));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="xs">
      <form onSubmit={submit}>
        <DialogTitle>Prorrogar o teste</DialogTitle>
        <DialogContent>
          <DialogContentText>O teste vai até o fim do dia escolhido. Uma empresa somente leitura que nunca pagou volta ao teste.</DialogContentText>
          {error && <Alert severity="error" sx={{ mt: 2 }}>{error}</Alert>}
          <TextField type="date" fullWidth label="Teste até" value={date} onChange={(e) => setDate(e.target.value)} sx={{ mt: 2 }} slotProps={{ inputLabel: { shrink: true }, htmlInput: { min: dateInput(new Date()) } }} />
        </DialogContent>
        <DialogActions>
          <Button onClick={onClose} disabled={busy}>
            Cancelar
          </Button>
          <Button type="submit" variant="contained" disabled={busy || !date}>
            Prorrogar
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
};
