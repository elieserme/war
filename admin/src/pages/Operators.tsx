import { useState } from "react";

import { AddOutlined, MoreVert } from "@mui/icons-material";
import {
  Alert,
  Button,
  Card,
  Chip,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  IconButton,
  LinearProgress,
  Menu,
  MenuItem,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  TextField,
} from "@mui/material";

import { type Account, api, nextPlatform } from "../api";
import { useAuth } from "../auth";
import { ConfirmDialog, errorMessage, StatusChip, useToast } from "../components/common";
import { PageHeader } from "../components/Layout";
import { formatDateTime } from "../format";
import { useLoad } from "../useLoad";

type Action = "block" | "unblock" | "reset-mfa";

const ACTIONS: Record<Action, { title: string; text: string; confirm: string; done: string; danger?: boolean }> = {
  block: {
    title: "Bloquear o operador?",
    text: "A conta não entra mais e as sessões abertas acabam.",
    confirm: "Bloquear",
    done: "Operador bloqueado.",
    danger: true,
  },
  unblock: { title: "Desbloquear o operador?", text: "A conta volta a entrar.", confirm: "Desbloquear", done: "Operador desbloqueado." },
  "reset-mfa": {
    title: "Remover o segundo fator?",
    text: "Para um celular perdido: as sessões acabam e o próximo login configura o app autenticador de novo.",
    confirm: "Remover",
    done: "Segundo fator removido.",
    danger: true,
  },
};

/** The accounts of the platform: create, rename, block, take the second factor off. */
export const OperatorList = () => {
  const { account: me, signOut } = useAuth();
  const { data, error, loading, reload } = useLoad(async () => (await api.get<Account[]>("/accounts")).filter((a) => a.role === "operator"), []);
  const [menu, setMenu] = useState<{ anchor: HTMLElement; account: Account } | null>(null);
  const [action, setAction] = useState<{ action: Action; account: Account } | null>(null);
  const [creating, setCreating] = useState(false);
  const { show, toast } = useToast();

  return (
    <>
      <PageHeader
        title="Operadores"
        subtitle="Quem administra a plataforma; todos entram com senha e app autenticador"
        actions={
          <Button variant="contained" startIcon={<AddOutlined />} onClick={() => setCreating(true)}>
            Novo operador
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
                  <TableCell>Nome</TableCell>
                  <TableCell>E-mail</TableCell>
                  <TableCell>Situação</TableCell>
                  <TableCell>Segundo fator</TableCell>
                  <TableCell>Último login</TableCell>
                  <TableCell width={56} />
                </TableRow>
              </TableHead>
              <TableBody>
                {data.map((account) => (
                  <TableRow key={account.id}>
                    <TableCell>
                      {account.name} {account.id === me?.id && <Chip size="small" label="Você" sx={{ ml: 1 }} />}
                    </TableCell>
                    <TableCell>{account.email}</TableCell>
                    <TableCell><StatusChip status={account.status} /></TableCell>
                    <TableCell>
                      <Chip size="small" variant="outlined" color={account.mfaEnabled ? "success" : "warning"} label={account.mfaEnabled ? "Ativo" : "Pendente"} />
                    </TableCell>
                    <TableCell>{formatDateTime(account.lastLoginAt)}</TableCell>
                    <TableCell>
                      <IconButton size="small" aria-label="Ações" onClick={(e) => setMenu({ anchor: e.currentTarget, account })}>
                        <MoreVert fontSize="small" />
                      </IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        </Card>
      )}
      <Menu anchorEl={menu?.anchor} open={!!menu} onClose={() => setMenu(null)}>
        {menu?.account.status === "active" ? (
          <MenuItem
            disabled={menu.account.id === me?.id}
            onClick={() => {
              setAction({ action: "block", account: menu.account });
              setMenu(null);
            }}
          >
            Bloquear
          </MenuItem>
        ) : (
          <MenuItem
            onClick={() => {
              if (menu) setAction({ action: "unblock", account: menu.account });
              setMenu(null);
            }}
          >
            Desbloquear
          </MenuItem>
        )}
        {!nextPlatform && <MenuItem
          disabled={!menu?.account.mfaEnabled}
          onClick={() => {
            if (menu) setAction({ action: "reset-mfa", account: menu.account });
            setMenu(null);
          }}
        >
          Remover segundo fator
        </MenuItem>}
      </Menu>
      {action && (
        <ConfirmDialog
          open
          title={ACTIONS[action.action].title}
          text={<><b>{action.account.name}</b> ({action.account.email}). {ACTIONS[action.action].text}</>}
          confirm={ACTIONS[action.action].confirm}
          danger={ACTIONS[action.action].danger}
          onClose={() => setAction(null)}
          onConfirm={async () => {
            await api.post(`/accounts/${action.account.id}/${action.action}`);
            show(ACTIONS[action.action].done);
            // Its own second factor taken off ends its own session
            if (action.account.id === me?.id && action.action === "reset-mfa") await signOut();
            else reload();
          }}
        />
      )}
      <CreateDialog
        open={creating}
        onClose={() => setCreating(false)}
        onCreated={() => {
          setCreating(false);
          show("Operador criado. Ele entra com a senha e configura o app autenticador.");
          reload();
        }}
      />
      {toast}
    </>
  );
};

const CreateDialog = ({ open, onClose, onCreated }: { open: boolean; onClose: () => void; onCreated: () => void }) => {
  const [form, setForm] = useState({ name: "", email: "", password: "" });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (field: keyof typeof form) => (e: React.ChangeEvent<HTMLInputElement>) => setForm((f) => ({ ...f, [field]: e.target.value }));
  const close = () => {
    setForm({ name: "", email: "", password: "" });
    setError(null);
    onClose();
  };
  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api.post("/accounts", form);
      setForm({ name: "", email: "", password: "" });
      onCreated();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open={open} onClose={busy ? undefined : close} fullWidth maxWidth="xs">
      <form onSubmit={submit}>
        <DialogTitle>Novo operador</DialogTitle>
        <DialogContent>
          {error && <Alert severity="error" sx={{ mb: 1 }}>{error}</Alert>}
          <TextField label="Nome" fullWidth required margin="dense" value={form.name} onChange={set("name")} autoFocus />
          <TextField label="E-mail" type="email" fullWidth required margin="dense" value={form.email} onChange={set("email")} />
          <TextField
            label="Senha inicial"
            type="password"
            fullWidth
            required
            margin="dense"
            autoComplete="new-password"
            value={form.password}
            onChange={set("password")}
            slotProps={nextPlatform ? { htmlInput: { minLength: 12, maxLength: 256 } } : undefined}
            helperText={nextPlatform ? "Use entre 12 e 256 caracteres e entregue a senha por um canal seguro." : "Passe a senha ao operador por um canal seguro; ele pode trocá-la em Minha conta."}
          />
        </DialogContent>
        <DialogActions>
          <Button onClick={close} disabled={busy}>
            Cancelar
          </Button>
          <Button type="submit" variant="contained" disabled={busy}>
            Criar
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
};
