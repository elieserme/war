import { useShow } from "@refinedev/core";

import { Box, Chip, Divider, Stack, Typography } from "@mui/material";
import { Show } from "@refinedev/mui";

import { HistoryPanel } from "../../components/HistoryPanel";
import type { Brand } from "../../models";
import { BRAND_FIELDS } from "./fields";

export const BrandShow = () => {
  const { query, showId } = useShow<Brand>();
  const record = query.data?.data;

  return (
    <>
      <Show>
        <Stack spacing={2}>
          <Box>
            <Typography variant="caption" color="text.secondary">
              Name
            </Typography>
            <Typography variant="h6">{record?.name}</Typography>
          </Box>
          <Divider />
          <Box>
            <Typography variant="caption" color="text.secondary">
              Models ({record?.models?.length ?? 0})
            </Typography>
            <Stack direction="row" spacing={1} sx={{ flexWrap: "wrap", gap: 1, mt: 1 }}>
              {(record?.models ?? []).map((model, index) => (
                <Chip key={model.id ?? index} label={model.name} />
              ))}
              {(record?.models ?? []).length === 0 && (
                <Typography variant="body2" color="text.secondary">
                  No models
                </Typography>
              )}
            </Stack>
          </Box>
        </Stack>
      </Show>
      <HistoryPanel resource="brands" permission="brands" id={showId?.toString()} fields={BRAND_FIELDS} />
    </>
  );
};
