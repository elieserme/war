import { useState } from "react";
import {
  Alert,
  Button,
  Card,
  CardContent,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { api } from "../api";
import { useAuth } from "../auth";
import { errorMessage } from "../components/common";

export function ResetFactor() {
  const { account } = useAuth();
  const [open, setOpen] = useState(false);
  const [email, setEmail] = useState("");
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [done, setDone] = useState(false);
  const own = email.trim().toLowerCase() === account?.email.toLowerCase();
  function close() {
    setOpen(false);
    setEmail("");
    setReason("");
    setError("");
  }
  async function reset() {
    setBusy(true);
    setError("");
    try {
      await api.post("/auth/reset-factor", {
        email: email.trim(),
        reason: reason.trim(),
      });
      close();
      setDone(true);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }
  if (!open)
    return (
      <>
        {done && (
          <Alert severity="success">
            Sessões revogadas. O administrador deverá cadastrar um novo
            autenticador ao entrar.
          </Alert>
        )}
        <Button
          sx={{ alignSelf: "flex-start" }}
          onClick={() => {
            setOpen(true);
            setDone(false);
          }}
        >
          Redefinir autenticador de outro administrador
        </Button>
      </>
    );
  return (
    <Card>
      <CardContent>
        <Stack spacing={2}>
          <Typography variant="h6">Redefinir segundo fator</Typography>
          <Alert severity="warning">
            Confirme a identidade do solicitante antes de prosseguir. Todas as
            sessões e os códigos de recuperação dele serão invalidados. A senha
            será mantida.
          </Alert>
          <TextField
            label="E-mail do administrador"
            type="email"
            required
            disabled={busy}
            value={email}
            error={own}
            helperText={
              own
                ? "Outro administrador precisa redefinir seu acesso."
                : undefined
            }
            onChange={(e) => setEmail(e.target.value)}
          />
          <TextField
            label="Justificativa da redefinição"
            multiline
            required
            disabled={busy}
            value={reason}
            helperText="Até 500 caracteres. Não inclua dados pessoais, senhas ou códigos."
            onChange={(e) => setReason(e.target.value)}
          />
          {error && <Alert severity="error">{error}</Alert>}
          <Stack direction="row" spacing={2}>
            <Button disabled={busy} onClick={close}>
              Cancelar
            </Button>
            <Button
              color="warning"
              variant="contained"
              disabled={
                busy ||
                own ||
                !email.trim() ||
                !reason.trim() ||
                reason.trim().length > 500
              }
              onClick={() => void reset()}
            >
              Confirmar redefinição
            </Button>
          </Stack>
        </Stack>
      </CardContent>
    </Card>
  );
}
