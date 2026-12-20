import { useState, type FormEvent } from "react";

import { Alert, Box, Button, TextField } from "@mui/material";

import { api, nextPlatform } from "../api";
import { useAuth } from "../auth";
import { errorMessage, Field, FieldGrid, Section, useToast } from "../components/common";
import { PageHeader } from "../components/Layout";
import { formatDateTime } from "../format";

/** The account signed in: its data and the change of password. */
export const MyAccount = () => {
  const { account } = useAuth();
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const { show, toast } = useToast();

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api.put("/auth/password", { currentPassword: current, newPassword: next });
      setCurrent("");
      setNext("");
      show("Senha trocada. As outras sessões foram encerradas.");
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <PageHeader title="Minha conta" />
      {account && (
        <Section title="Conta">
          <FieldGrid>
            <Field label="Nome">{account.name}</Field>
            <Field label="E-mail">{account.email}</Field>
            <Field label="Segundo fator">{account.mfaEnabled ? "Ativo" : "Pendente"}</Field>
            <Field label="Último login">{formatDateTime(account.lastLoginAt)}</Field>
          </FieldGrid>
        </Section>
      )}
      <Section title="Trocar a senha">
        <Box component="form" onSubmit={submit} sx={{ maxWidth: 400 }}>
          {error && <Alert severity="error" sx={{ mb: 1 }}>{error}</Alert>}
          <TextField label="Senha atual" type="password" fullWidth required margin="dense" autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} />
          <TextField label="Nova senha" type="password" fullWidth required margin="dense" autoComplete="new-password"
            helperText={nextPlatform ? "Use de 12 a 256 caracteres. As outras sessões serão encerradas." : undefined}
            slotProps={nextPlatform ? { htmlInput: { minLength: 12, maxLength: 256 } } : undefined}
            value={next} onChange={(e) => setNext(e.target.value)} />
          <Button type="submit" variant="contained" disabled={busy} sx={{ mt: 2 }}>
            Trocar a senha
          </Button>
        </Box>
      </Section>
      {toast}
    </>
  );
};
