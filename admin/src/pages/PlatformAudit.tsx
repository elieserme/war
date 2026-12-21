import { useState } from "react";
import { Link } from "react-router-dom";
import {
  Alert,
  Button,
  Card,
  CardContent,
  Container,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { api } from "../api";
import { useAuth } from "../auth";
import { useLoad } from "../useLoad";

const actions: Record<string, string> = {
  factor_reset: "Autenticador redefinido",
  recovery_code_used: "Código de recuperação usado",
  authentication_failed: "Falha na autenticação",
  challenge_created: "Segundo fator solicitado",
  mfa_verified: "Segundo fator confirmado",
  created: "Conta criada",
  session_rotated: "Sessão renovada",
  password_changed: "Senha alterada",
  operator_created: "Operador criado",
  operator_blocked: "Operador bloqueado",
  operator_unblocked: "Operador desbloqueado",
  session_revoked: "Sessão revogada",
  signed_out: "Sessão encerrada",
};
type Entry = {
  id: string;
  createdAt: string;
  action: string;
  accountEmail: string;
  actorEmail?: string | null;
  reason?: string | null;
};
type Page = { items: Entry[]; next: string | null };
const date = new Intl.DateTimeFormat("pt-BR", {
  dateStyle: "short",
  timeStyle: "medium",
  timeZone: "America/Sao_Paulo",
});

export function PlatformAudit() {
  const { signOut } = useAuth();
  const [actor, setActor] = useState("");
  const [target, setTarget] = useState("");
  const [action, setAction] = useState("");
  const [filters, setFilters] = useState("");
  const [pages, setPages] = useState<string[]>([]);
  const after = pages[pages.length - 1];
  const params = new URLSearchParams(filters);
  if (after) params.set("after", after);
  const path = "/audit?" + params.toString();
  const { data, loading, error, reload } = useLoad(
    (signal) => api.get<Page>(path, signal),
    [path],
  );
  const next = data?.next;
  return (
    <Container maxWidth="md" sx={{ py: 5 }}>
      <Stack spacing={3}>
        <Stack direction="row" sx={{ justifyContent: "space-between" }}>
          <Button component={Link} to="/">
            Voltar aos reembolsos
          </Button>
          <Button onClick={() => void signOut()}>Sair</Button>
        </Stack>
        <Typography variant="h4" component="h1">
          Auditoria de acesso
        </Typography>
        <Typography>
          Contas administrativas da plataforma · Horário de São Paulo
        </Typography>
        <Stack
          component="form"
          spacing={2}
          onSubmit={(event) => {
            event.preventDefault();
            const params = new URLSearchParams();
            if (actor.trim()) params.set("actorEmail", actor.trim());
            if (target.trim()) params.set("accountEmail", target.trim());
            if (action) params.set("action", action);
            if (filters === params.toString() && !after) reload();
            setPages([]);
            setFilters(params.toString());
          }}
        >
          <Stack direction={{ xs: "column", sm: "row" }} spacing={2}>
            <TextField
              fullWidth
              label="E-mail do responsável"
              type="email"
              value={actor}
              onChange={(e) => setActor(e.target.value)}
            />
            <TextField
              fullWidth
              label="E-mail da conta afetada"
              type="email"
              value={target}
              onChange={(e) => setTarget(e.target.value)}
            />
          </Stack>
          <Stack direction="row" spacing={2}>
            <TextField
              select
              fullWidth
              label="Ação"
              value={action}
              onChange={(e) => setAction(e.target.value)}
            >
              <MenuItem value="">Todas</MenuItem>
              {Object.entries(actions).map(([key, label]) => (
                <MenuItem key={key} value={key}>
                  {label}
                </MenuItem>
              ))}
            </TextField>
            <Button variant="contained" type="submit" disabled={loading}>
              Consultar
            </Button>
          </Stack>
        </Stack>
        {loading ? (
          <Typography>Consultando eventos…</Typography>
        ) : error ? (
          <Alert severity="error">{error}</Alert>
        ) : (
          <>
            {!data?.items.length && (
              <Alert severity="info">Nenhum evento encontrado.</Alert>
            )}
            {data?.items.map((entry) => (
              <Card key={entry.id} sx={{ overflowWrap: "anywhere" }}>
                <CardContent>
                  <Typography variant="caption">
                    {date.format(new Date(entry.createdAt))}
                  </Typography>
                  <Typography variant="h6">
                    {actions[entry.action] ?? entry.action}
                  </Typography>
                  <Typography>Conta afetada · {entry.accountEmail}</Typography>
                  <Typography>
                    Responsável · {entry.actorEmail ?? "Não identificado"}
                  </Typography>
                  {entry.reason && (
                    <Typography sx={{ mt: 1 }}>
                      Justificativa · {entry.reason}
                    </Typography>
                  )}
                </CardContent>
              </Card>
            ))}
            <Stack direction="row" spacing={2}>
              {after && (
                <Button onClick={() => setPages(pages.slice(0, -1))}>
                  Anterior
                </Button>
              )}
              {next && (
                <Button onClick={() => setPages([...pages, next])}>
                  Próxima
                </Button>
              )}
            </Stack>
          </>
        )}
      </Stack>
    </Container>
  );
}
