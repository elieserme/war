import { useState, type ReactNode } from "react";

import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  Chip,
  Dialog,
  DialogActions,
  DialogContent,
  DialogContentText,
  DialogTitle,
  Snackbar,
  TextField,
  Typography,
} from "@mui/material";

import { ApiError } from "../api";

const STATUS: Record<string, { label: string; color: "success" | "error" | "warning" | "default" }> = {
  active: { label: "Ativa", color: "success" },
  suspended: { label: "Bloqueada", color: "error" },
  blocked: { label: "Bloqueada", color: "error" },
  cancelled: { label: "Cancelada", color: "default" },
  invited: { label: "Convidada", color: "warning" },
};

export const StatusChip = ({ status }: { status: string }) => {
  const known = STATUS[status] ?? { label: status, color: "default" as const };
  return <Chip size="small" label={known.label} color={known.color} variant="outlined" />;
};

/** A label and its value, in the cards of a detail. */
export const Field = ({ label, children }: { label: string; children: ReactNode }) => (
  <Box sx={{ minWidth: 0 }}>
    <Typography variant="caption" color="text.secondary" component="div">
      {label}
    </Typography>
    <Typography variant="body2" component="div" sx={{ overflowWrap: "anywhere" }}>
      {children ?? "—"}
    </Typography>
  </Box>
);

export const Section = ({ title, children, action }: { title: string; children: ReactNode; action?: ReactNode }) => (
  <Card sx={{ mb: 2 }}>
    <CardContent>
      <Box sx={{ display: "flex", alignItems: "center", mb: 2 }}>
        <Typography variant="h6" sx={{ flexGrow: 1, fontSize: 16 }}>
          {title}
        </Typography>
        {action}
      </Box>
      {children}
    </CardContent>
  </Card>
);

export const FieldGrid = ({ children }: { children: ReactNode }) => (
  <Box sx={{ display: "grid", gap: 2, gridTemplateColumns: { xs: "1fr", sm: "repeat(2, 1fr)", md: "repeat(4, 1fr)" } }}>
    {children}
  </Box>
);

/** The message of an error of the API, or of anything else. */
export const errorMessage = (error: unknown): string =>
  error instanceof ApiError ? error.message : error instanceof Error ? error.message : "Erro inesperado.";

/**
 * A confirmation; with `reason`, it asks why (kept with the block and shown in the audit).
 * onConfirm receives the reason; an error of it shows in the dialog.
 */
export const ConfirmDialog = ({
  open,
  title,
  text,
  confirm,
  danger,
  reason,
  onClose,
  onConfirm,
}: {
  open: boolean;
  title: string;
  text: ReactNode;
  confirm: string;
  danger?: boolean;
  reason?: boolean;
  onClose: () => void;
  onConfirm: (reason: string) => Promise<unknown>;
}) => {
  const [value, setValue] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const close = () => {
    setValue("");
    setError(null);
    onClose();
  };
  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      await onConfirm(value.trim());
      close();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open={open} onClose={busy ? undefined : close} fullWidth maxWidth="xs">
      <DialogTitle>{title}</DialogTitle>
      <DialogContent>
        <DialogContentText component="div">{text}</DialogContentText>
        {reason && (
          <TextField
            autoFocus
            fullWidth
            multiline
            minRows={2}
            label="Motivo"
            value={value}
            onChange={(event) => setValue(event.target.value)}
            slotProps={{ htmlInput: { maxLength: 500 } }}
            sx={{ mt: 2 }}
          />
        )}
        {error && (
          <Alert severity="error" sx={{ mt: 2 }}>
            {error}
          </Alert>
        )}
      </DialogContent>
      <DialogActions>
        <Button onClick={close} disabled={busy}>
          Cancelar
        </Button>
        <Button
          variant="contained"
          color={danger ? "error" : "primary"}
          onClick={submit}
          disabled={busy || (reason && !value.trim())}
        >
          {confirm}
        </Button>
      </DialogActions>
    </Dialog>
  );
};

/** A short message at the bottom. */
export function useToast() {
  const [message, setMessage] = useState<string | null>(null);
  const toast = (
    <Snackbar open={!!message} autoHideDuration={4000} onClose={() => setMessage(null)} message={message} anchorOrigin={{ vertical: "bottom", horizontal: "center" }} />
  );
  return { show: setMessage, toast };
}
