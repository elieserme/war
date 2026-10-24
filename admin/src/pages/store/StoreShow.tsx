import { useShow } from "@refinedev/core";

import { Box, Divider, Stack, Typography } from "@mui/material";
import { Show } from "@refinedev/mui";

import { HistoryPanel } from "../../components/HistoryPanel";
import type { Store } from "../../models";
import { STORE_FIELDS } from "./fields";

export const StoreShow = () => {
  const { query, showId } = useShow<Store>();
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
              CNPJ
            </Typography>
            <Typography variant="body1">{record?.cnpj}</Typography>
          </Box>
        </Stack>
      </Show>
      <HistoryPanel resource="stores" permission="stores" id={showId?.toString()} fields={STORE_FIELDS} />
    </>
  );
};