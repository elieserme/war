import { useState } from "react";
import {
  Alert,
  Button,
  Card,
  CardContent,
  Container,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { api } from "../api";
import { useAuth } from "../auth";
import { ResetFactor } from "./ResetFactor";
import { Link } from "react-router-dom";
import { errorMessage } from "../components/common";

type Notice = { paymentId: string; cumulativeAmount: string };
type Review = {
  approvedPaymentId: string | null;
  pending: Notice[];
  dismissed: {
    paymentId: string;
    reason: string;
    dismissedAt: string;
    administratorId: string;
  }[];
};
const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const money = new Intl.NumberFormat("pt-BR", {
  style: "currency",
  currency: "BRL",
});

export function RefundReviews() {
  const { signOut, account } = useAuth();
  const [reference, setReference] = useState("");
  const [result, setResult] = useState<Review>();
  const [selected, setSelected] = useState<Notice>();
  const [reason, setReason] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const parts = reference.trim().split("/");
  const valid = parts.length === 3 && parts.every((part) => guid.test(part));
  const path =
    "/tenants/" +
    parts[0] +
    "/companies/" +
    parts[1] +
    "/invoices/" +
    parts[2] +
    "/refund-reviews";
  async function load(dismiss?: Notice) {
    if (!valid || busy) return;
    setBusy(true);
    setError("");
    try {
      if (dismiss) {
        await api.post(path + "/dismiss", {
          ...dismiss,
          reason: reason.trim(),
        });
      }
      setSelected(undefined);
      setReason("");
      setResult(undefined);
      setResult(await api.get<Review>(path));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <Container maxWidth="md" sx={{ py: 5 }}>
      <Stack spacing={3}>
        <Stack
          direction="row"
          sx={{
            justifyContent: "space-between",
            alignItems: "center",
            flexWrap: "wrap",
          }}
        >
          <Typography variant="h6">decisao.net · Plataforma</Typography>
          <Stack direction="row" sx={{ flexWrap: "wrap" }}>
            <Button component={Link} to="/operators">
              Operadores
            </Button>
            <Button component={Link} to="/audit">
              Auditoria
            </Button>
            <Button component={Link} to="/account">
              Minha conta
            </Button>
            <Button onClick={() => void signOut()}>Sair</Button>
          </Stack>
        </Stack>
        <ResetFactor />
        <Typography variant="h4" component="h1">
          Revisão de reembolsos
        </Typography>
        <Typography>
          Olá, {account?.name}. Cole a referência exibida na assinatura da
          empresa pagadora para conferir os avisos de uma fatura.
        </Typography>
        <TextField
          label="Referência para revisão"
          disabled={busy}
          value={reference}
          onChange={(e) => {
            setReference(e.target.value);
            setSelected(undefined);
            setResult(undefined);
            setError("");
            setReason("");
          }}
          helperText="Tenant / empresa / fatura, separados por barras e sem espaços"
        />
        <Button
          variant="contained"
          disabled={!valid || busy}
          onClick={() => void load()}
        >
          Consultar fatura
        </Button>
        {error && <Alert severity="error">{error}</Alert>}
        {result && (
          <>
            <Typography>
              Pagamento confirmado ·{" "}
              {result.approvedPaymentId ?? "Aguardando baixa"}
            </Typography>
            {!result.pending.length && (
              <Alert severity="success">
                Nenhum aviso pendente nesta fatura.
              </Alert>
            )}
            {result.pending.map((notice) => (
              <Card key={notice.paymentId}>
                <CardContent>
                  <Stack spacing={2}>
                    <Typography variant="h6">
                      {money.format(Number(notice.cumulativeAmount))}
                    </Typography>
                    <Typography>
                      Aviso do pagamento {notice.paymentId}
                    </Typography>
                    {!result.approvedPaymentId ? (
                      <Alert severity="info">
                        A revisão aguarda a confirmação do pagamento.
                      </Alert>
                    ) : selected === notice ? (
                      <>
                        <Alert severity="warning">
                          Confirme a divergência dos identificadores. O
                          encerramento é definitivo e preserva o pagamento, os
                          créditos e as vagas.
                        </Alert>
                        <TextField
                          multiline
                          required
                          label="Justificativa"
                          helperText="Até 500 caracteres. Omita dados pessoais e credenciais."
                          value={reason}
                          disabled={busy}
                          onChange={(e) => setReason(e.target.value)}
                        />
                        <Stack direction="row" spacing={2}>
                          <Button
                            onClick={() => setSelected(undefined)}
                            disabled={busy}
                          >
                            Cancelar
                          </Button>
                          <Button
                            variant="contained"
                            color="warning"
                            disabled={
                              busy ||
                              !reason.trim() ||
                              reason.trim().length > 500
                            }
                            onClick={() => void load(notice)}
                          >
                            Confirmar encerramento
                          </Button>
                        </Stack>
                      </>
                    ) : (
                      <Button
                        disabled={busy}
                        onClick={() => {
                          setSelected(notice);
                          setReason("");
                        }}
                      >
                        Encerrar como incompatível
                      </Button>
                    )}
                  </Stack>
                </CardContent>
              </Card>
            ))}
            {result.dismissed.map((item) => (
              <Card key={item.paymentId + item.dismissedAt}>
                <CardContent>
                  <Typography variant="subtitle1">
                    Aviso encerrado · {item.paymentId}
                  </Typography>
                  <Typography>{item.reason}</Typography>
                  <Typography variant="caption">
                    {new Date(item.dismissedAt).toLocaleString("pt-BR", {
                      timeZone: "America/Sao_Paulo",
                    })}{" "}
                    (São Paulo) · {item.administratorId}
                  </Typography>
                </CardContent>
              </Card>
            ))}
          </>
        )}
      </Stack>
    </Container>
  );
}
