import { useShow } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import { Box, Divider, Stack, Typography } from "@mui/material";
import { Show } from "@refinedev/mui";

import { HistoryPanel } from "../../components/HistoryPanel";
import type { Store } from "../../models";
import { formatCnpj } from "../../shared/documents";
import { STORE_FIELDS, STORE_FORMATS } from "./fields";

export const StoreShow = () => {
  const { t } = useTranslation();
  const { query, showId } = useShow<Store>();
  const record = query.data?.data;

  return (
    <>
      <Show>
        <Stack spacing={2}>
          <Box>
            <Typography variant="caption" color="text.secondary">
              {t("stores.fields.name")}
            </Typography>
            <Typography variant="h6">{record?.name}</Typography>
          </Box>
          <Divider />
          <Box>
            <Typography variant="caption" color="text.secondary">
              {t("stores.fields.cnpj")}
            </Typography>
            <Typography variant="body1">{formatCnpj(record?.cnpj) || "—"}</Typography>
          </Box>
        </Stack>
      </Show>
      <HistoryPanel resource="stores" permission="stores" id={showId?.toString()} fields={STORE_FIELDS} formats={STORE_FORMATS} />
    </>
  );
};