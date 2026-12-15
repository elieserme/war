import { useState, type ReactNode } from "react";
import { Link as RouterLink } from "react-router-dom";

import { Alert, Box, Card, CardActionArea, CardContent, LinearProgress, TextField, Typography } from "@mui/material";

import { api } from "../api";
import { PageHeader } from "../components/Layout";
import { formatInteger, formatMoney } from "../format";
import { useLoad } from "../useLoad";

interface DashboardData {
  month: string;
  companies: { total: number; blocked: number; withoutSubscription: number; trialing: number; active: number; pastDue: number; readOnly: number; canceled: number };
  mrr: string;
  payingCompanies: number;
  revenue: { received: string; refunded: string; net: string; commissions: string };
  signups: number;
  trialConversion: { ended: number; converted: number; rate: string | null };
  cancellations: number;
  overdue: { companies: number; amount: string };
}

const currentMonth = () => new Date().toLocaleDateString("sv-SE").slice(0, 7);

const Kpi = ({ label, value, detail, to }: { label: string; value: ReactNode; detail?: ReactNode; to?: string }) => {
  const body = (
    <CardContent>
      <Typography variant="caption" color="text.secondary" component="div">{label}</Typography>
      <Typography variant="h5" component="div" sx={{ fontWeight: 600, my: 0.5, fontVariantNumeric: "tabular-nums" }}>{value}</Typography>
      {detail && <Typography variant="body2" color="text.secondary" component="div">{detail}</Typography>}
    </CardContent>
  );
  return <Card variant="outlined">{to ? <CardActionArea component={RouterLink} to={to} sx={{ height: "100%" }}>{body}</CardActionArea> : body}</Card>;
};

const Grid = ({ title, children }: { title: string; children: ReactNode }) => (
  <Box sx={{ mb: 3 }}>
    <Typography variant="overline" color="text.secondary" component="h2">{title}</Typography>
    <Box sx={{ display: "grid", gap: 2, gridTemplateColumns: { xs: "1fr", sm: "repeat(2, 1fr)", lg: "repeat(4, 1fr)" } }}>{children}</Box>
  </Box>
);

/** The numbers of the platform: of now and of the month chosen (10 §4.2). */
export const Dashboard = () => {
  const [month, setMonth] = useState(currentMonth());
  const { data, error, loading } = useLoad((signal) => api.get<DashboardData>(`/dashboard?month=${month}`, signal), [month]);
  const isCurrent = month === currentMonth();
  return (
    <>
      <PageHeader
        title="Painel"
        subtitle="Assinaturas, receita e inadimplência da plataforma"
        actions={
          <TextField
            type="month"
            label="Mês"
            size="small"
            value={month}
            onChange={(e) => e.target.value && setMonth(e.target.value)}
            slotProps={{ inputLabel: { shrink: true } }}
          />
        }
      />
      {loading && <LinearProgress sx={{ mb: 2 }} />}
      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}
      {data && (
        <>
          <Grid title="Agora">
            <Kpi label="MRR" value={formatMoney(data.mrr)} detail={`${formatInteger(data.payingCompanies)} empresas pagantes`} to="/reports?name=mrr" />
            <Kpi
              label="Empresas"
              value={formatInteger(data.companies.total)}
              detail={`${formatInteger(data.companies.trialing)} em teste · ${formatInteger(data.companies.active)} ativas`}
              to="/companies"
            />
            <Kpi
              label="Com atraso"
              value={formatInteger(data.companies.pastDue + data.companies.readOnly)}
              detail={`${formatInteger(data.companies.pastDue)} vencidas · ${formatInteger(data.companies.readOnly)} só leitura · ${formatInteger(data.companies.blocked)} bloqueadas`}
            />
            <Kpi label="Inadimplência" value={formatMoney(data.overdue.amount)} detail={`${formatInteger(data.overdue.companies)} empresas com fatura vencida`} to="/reports?name=overdue" />
          </Grid>
          <Grid title={isCurrent ? "Este mês" : `Em ${data.month.slice(5)}/${data.month.slice(0, 4)}`}>
            <Kpi
              label="Receita líquida"
              value={formatMoney(data.revenue.net)}
              detail={`${formatMoney(data.revenue.received)} recebidos · ${formatMoney(data.revenue.refunded)} reembolsados`}
              to="/reports?name=revenue"
            />
            <Kpi label="Novos cadastros" value={formatInteger(data.signups)} />
            <Kpi
              label="Conversão do teste"
              value={data.trialConversion.rate === null ? "—" : `${Number(data.trialConversion.rate).toLocaleString("pt-BR", { maximumFractionDigits: 1 })}%`}
              detail={`${formatInteger(data.trialConversion.converted)} de ${formatInteger(data.trialConversion.ended)} testes encerrados pagaram`}
            />
            <Kpi label="Cancelamentos" value={formatInteger(data.cancellations)} detail={`Comissões do mês: ${formatMoney(data.revenue.commissions)}`} to="/reports?name=cancellations" />
          </Grid>
        </>
      )}
    </>
  );
};
