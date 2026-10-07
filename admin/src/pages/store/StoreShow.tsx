import { useShow } from "@refinedev/core";

import { Box, Divider, Stack, Typography } from "@mui/material";
import { Show } from "@refinedev/mui";

import type { Store } from "../../models";

export const StoreShow = () => {
  const { query } = useShow<Store>();
  const record = query.data?.data;

  return (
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
  );
};