import { useState, type FormEvent, type ReactNode } from "react";

import { Alert, Box, Button, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle, InputAdornment, TextField } from "@mui/material";

import { errorMessage } from "./common";

export interface FormField {
  name: string;
  label: string;
  type?: "text" | "money" | "number" | "date" | "multiline";
  required?: boolean;
  helper?: string;
  initial?: string;
  adornment?: string;
}

/** A dialog of a few fields that posts them: the action of an operator. */
export const FormDialog = ({
  title,
  text,
  fields,
  confirm,
  danger,
  onClose,
  onSubmit,
}: {
  title: string;
  text?: ReactNode;
  fields: FormField[];
  confirm: string;
  danger?: boolean;
  onClose: () => void;
  onSubmit: (values: Record<string, string>) => Promise<unknown>;
}) => {
  const [values, setValues] = useState<Record<string, string>>(() => Object.fromEntries(fields.map((f) => [f.name, f.initial ?? ""])));
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const missing = fields.some((f) => f.required && !values[f.name]?.trim());
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await onSubmit(Object.fromEntries(Object.entries(values).map(([k, v]) => [k, v.trim()])));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="xs">
      <form onSubmit={submit}>
        <DialogTitle>{title}</DialogTitle>
        <DialogContent>
          {text && <DialogContentText component="div">{text}</DialogContentText>}
          {error && (
            <Alert severity="error" sx={{ mt: 2 }}>
              {error}
            </Alert>
          )}
          <Box sx={{ display: "flex", flexDirection: "column", gap: 2, mt: 2 }}>
            {fields.map((f, i) => (
              <TextField
                key={f.name}
                autoFocus={i === 0}
                label={f.label}
                required={f.required}
                type={f.type === "date" ? "date" : f.type === "number" ? "number" : "text"}
                multiline={f.type === "multiline"}
                minRows={f.type === "multiline" ? 2 : undefined}
                value={values[f.name]}
                onChange={(e) => setValues((v) => ({ ...v, [f.name]: e.target.value }))}
                helperText={f.helper}
                slotProps={{
                  inputLabel: f.type === "date" ? { shrink: true } : undefined,
                  htmlInput: { maxLength: f.type === "multiline" || f.type === "text" ? 500 : undefined, inputMode: f.type === "money" ? "decimal" : undefined },
                  input:
                    f.type === "money" || f.adornment
                      ? { [f.type === "money" ? "startAdornment" : "endAdornment"]: <InputAdornment position={f.type === "money" ? "start" : "end"}>{f.type === "money" ? "R$" : f.adornment}</InputAdornment> }
                      : undefined,
                }}
              />
            ))}
          </Box>
        </DialogContent>
        <DialogActions>
          <Button onClick={onClose} disabled={busy}>
            Cancelar
          </Button>
          <Button type="submit" variant="contained" color={danger ? "error" : "primary"} disabled={busy || missing}>
            {confirm}
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
};

/** A value typed in reais (1.234,56 or 1234.56) as the API takes it ("1234.56"); "" stays "". */
export const moneyInput = (text: string) => {
  const clean = text.replace(/\s|R\$/g, "");
  if (!clean) return "";
  return clean.includes(",") ? clean.replace(/\./g, "").replace(",", ".") : clean;
};

/** The end of a day typed in a date input, in the browser's zone, as an instant. */
export const endOfDay = (date: string) => new Date(`${date}T23:59:59`).toISOString();
