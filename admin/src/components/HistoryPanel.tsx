import { useCustom } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import { Alert, Box, Card, CardContent, Chip, Divider, Skeleton, Stack, Typography } from "@mui/material";

import { type Revision, formatTimestamp, formatValue, useCan, useUserName, permissionCode } from "../history";

type HistoryPanelProps = {
  resource: string;
  permission: string;
  id: string | undefined;
  /** Translation keys of the labels of the fields, in the order they are shown; other fields are left out. */
  fields: Record<string, string>;
  /** How a field is shown, when not as plain text (e.g. the CNPJ with its mask). */
  formats?: Record<string, (value: unknown) => string>;
};

const TYPE_LABEL = {
  create: "history.created",
  update: "history.updated",
  delete: "history.deleted",
  restore: "history.restored",
} as const;
const TYPE_COLOR = { create: "success", update: "info", delete: "error", restore: "warning" } as const;

type Change = { field: string; before?: string; after: string };

// The fields that differ from the previous revision; on a create, every field set
function changes(revision: Revision<Record<string, unknown>>, previous: Revision<Record<string, unknown>> | undefined,
  fields: Record<string, string>, formats: Record<string, (value: unknown) => string>): Change[] {
  return Object.entries(fields).flatMap(([field, label]) => {
    const format = (value: unknown) => (value === null || value === undefined || value === "" ? "—" : (formats[field] ?? formatValue)(value));
    const after = format(revision.data?.[field]);
    if (!previous) {
      return after === "—" ? [] : [{ field: label, after }];
    }
    const before = format(previous.data?.[field]);
    return before === after ? [] : [{ field: label, before, after }];
  });
}

/** The change log of one record, newest first, for users with {permission}.audit. */
export const HistoryPanel = ({ resource, permission, id, fields, formats = {} }: HistoryPanelProps) => {
  const { t } = useTranslation();
  const canAudit = useCan(permissionCode(permission, "audit"));
  const userName = useUserName();

  const { data, isLoading, error } = useCustom<Revision<Record<string, unknown>>[]>({
    url: `/${resource}/${encodeURIComponent(id ?? "")}/revisions`,
    method: "get",
    queryOptions: { enabled: canAudit && !!id },
    errorNotification: false,
  });

  if (!canAudit) {
    return null;
  }

  const revisions = data?.data ?? [];

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h6" sx={{ mb: 2 }}>
          {t("history.title")}
        </Typography>
        {isLoading && <Skeleton variant="rounded" height={80} />}
        {error && <Alert severity="error">{error.message}</Alert>}
        <Stack divider={<Divider flexItem />} spacing={2}>
          {revisions
            .map((revision, index) => ({
              revision,
              // The API records a restore as a create after the delete
              kind: revision.type === "create" && index > 0 ? ("restore" as const) : revision.type,
              changes: changes(revision, revisions[index - 1], fields, formats),
            }))
            .reverse()
            .map(({ revision, kind, changes }) => (
              <Box key={revision.revision}>
                <Box sx={{ display: "flex", alignItems: "center", gap: 1, flexWrap: "wrap" }}>
                  <Chip size="small" color={TYPE_COLOR[kind]} label={t(TYPE_LABEL[kind])} />
                  <Typography variant="subtitle2">{userName(revision.userId)}</Typography>
                  <Typography variant="caption" color="text.secondary">
                    {formatTimestamp(revision.timestamp)}
                  </Typography>
                </Box>
                {revision.type !== "delete" && changes.length > 0 && (
                  <Box component="ul" sx={{ m: 0, mt: 1, pl: 2.5 }}>
                    {changes.map((change) => (
                      <Typography component="li" variant="body2" key={change.field}>
                        <strong>{t(change.field)}</strong>:{" "}
                        {change.before !== undefined && (
                          <Box component="span" sx={{ color: "text.secondary", textDecoration: "line-through" }}>
                            {change.before}
                          </Box>
                        )}
                        {change.before !== undefined && " → "}
                        {change.after}
                      </Typography>
                    ))}
                  </Box>
                )}
                {revision.type === "update" && changes.length === 0 && (
                  <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
                    {t("history.noVisibleChange")}
                  </Typography>
                )}
              </Box>
            ))}
        </Stack>
      </CardContent>
    </Card>
  );
};
