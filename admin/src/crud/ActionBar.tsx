import { useState } from "react";
import { useInvalidate, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";
import { Link, useNavigate } from "react-router-dom";

import { Button, Dialog, DialogActions, DialogContent, DialogTitle, Stack, Typography } from "@mui/material";

import { ApiHttpError, request } from "../dataProvider";
import { useCan } from "../history";
import { FormFields } from "./FormFields";
import type { ActionDef, ResourceDef, Values } from "./types";

type ActionBarProps = {
  def: ResourceDef;
  record: Values;
  refresh: () => unknown;
};

/** The actions of a document (confirm, cancel, receive...) with their dialogs. */
export const ActionBar = ({ def, record, refresh }: ActionBarProps) => {
  const [active, setActive] = useState<ActionDef | null>(null);
  const { t } = useTranslation();
  const actions = (def.actions ?? []).filter((action) => !action.visible || action.visible(record));
  if (actions.length === 0 && !def.links?.length) return null;

  return (
    <>
      <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
        {actions.map((action) => (
          <ActionButton key={action.key} action={action} onClick={() => setActive(action)} />
        ))}
        {def.links?.map((link) => (
          <Button key={link.label} component={Link} to={link.to(record)} startIcon={link.icon}>
            {t(link.label)}
          </Button>
        ))}
      </Stack>
      {active && (
        <ActionDialog def={def} action={active} record={record} refresh={refresh} onClose={() => setActive(null)} />
      )}
    </>
  );
};

const ActionButton = ({ action, onClick }: { action: ActionDef; onClick: () => void }) => {
  const { t } = useTranslation();
  const allowed = useCan(action.permission ?? "*");
  if (action.permission && !allowed) return null;
  return (
    <Button variant={action.variant ?? "outlined"} color={action.color ?? "primary"} startIcon={action.icon} onClick={onClick}>
      {t(action.label)}
    </Button>
  );
};

type ActionDialogProps = ActionBarProps & { action: ActionDef; onClose: () => void };

const ActionDialog = ({ def, action, record, refresh, onClose }: ActionDialogProps) => {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const invalidate = useInvalidate();
  const { open } = useNotification();
  const [busy, setBusy] = useState(false);
  const { control, handleSubmit, setError, formState } = useForm<Values>({ defaultValues: action.initial?.(record) ?? {} });

  const submit = async (values: Values) => {
    setBusy(true);
    try {
      const path = typeof action.path === "function" ? action.path(record) : action.path;
      const body = action.body ? action.body(values, record) : action.fields ? values : undefined;
      const result = await request<Values>(`/${def.name}/${encodeURIComponent(String(record.id))}/${path}`, {
        method: action.method ?? "POST",
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      open?.({ type: "success", message: t(action.success ?? "actions.done") });
      await invalidate({ resource: def.name, invalidates: ["list", "detail"] });
      onClose();
      if (action.navigateTo && result) {
        navigate(action.navigateTo(result, record));
      } else {
        await refresh();
      }
    } catch (error) {
      // 422: the messages go to the inputs of the dialog
      if (error instanceof ApiHttpError && error.errors) {
        Object.entries(error.errors).forEach(([field, messages]) => setError(field, { message: messages.join(" ") }));
      }
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth={action.fields?.some((f) => f.type === "array") ? "md" : "sm"}>
      <DialogTitle>{t(action.label)}</DialogTitle>
      <DialogContent dividers>
        {action.fields ? (
          <FormFields fields={action.fields} control={control as never} errors={formState.errors} scope={`${def.key}.actionFields`} />
        ) : (
          <Typography>{t(action.confirm ?? "actions.confirm")}</Typography>
        )}
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose} disabled={busy}>
          {t("buttons.cancel")}
        </Button>
        <Button variant="contained" color={action.color === "inherit" ? "primary" : (action.color ?? "primary")} disabled={busy}
          onClick={() => void handleSubmit(submit)()}>
          {t(action.label)}
        </Button>
      </DialogActions>
    </Dialog>
  );
};
