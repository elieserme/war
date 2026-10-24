import { useShow } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import { Box, Divider, Stack, Typography } from "@mui/material";
import { Show } from "@refinedev/mui";

import { HistoryPanel } from "../../components/HistoryPanel";
import type { Color } from "../../models";
import { COLOR_FIELDS } from "./fields";

export const ColorShow = () => {
  const { t } = useTranslation();
  const { query, showId } = useShow<Color>();
  const record = query.data?.data;

  return (
    <>
      <Show>
        <Stack spacing={2}>
          <Box>
            <Typography variant="caption" color="text.secondary">
              {t("colors.fields.name")}
            </Typography>
            <Typography variant="h6">{record?.name}</Typography>
          </Box>
          <Divider />
          <Box>
            <Typography variant="caption" color="text.secondary">
              {t("colors.fields.rgb")}
            </Typography>
            <Box sx={{ display: "flex", alignItems: "center", gap: 1.5, mt: 0.5 }}>
              <Box
                sx={{
                  width: 28,
                  height: 28,
                  borderRadius: 0.75,
                  border: "1px solid",
                  borderColor: "divider",
                  bgcolor: record?.rgb || "transparent",
                }}
              />
              <Typography variant="body1">{record?.rgb}</Typography>
            </Box>
          </Box>
        </Stack>
      </Show>
      <HistoryPanel resource="colors" permission="colors" id={showId?.toString()} fields={COLOR_FIELDS} />
    </>
  );
};
