import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";

import { Button } from "@mui/material";
import { DeleteSweepOutlined } from "@mui/icons-material";

import { useCan } from "../history";

/** Link to /{resource}/trash for users with {permission}.trash. */
export const TrashButton = ({ resource, permission }: { resource: string; permission: string }) => {
  const { t } = useTranslation();
  return useCan(`${permission}.trash`) ? (
    <Button component={Link} to={`/${resource}/trash`} variant="outlined" startIcon={<DeleteSweepOutlined />}>
      {t("common.trash")}
    </Button>
  ) : null;
};
