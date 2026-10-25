import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";

import { Button } from "@mui/material";
import { DeleteSweepOutlined } from "@mui/icons-material";

import { useCan, permissionCode } from "../history";

/** Link to /{resource}/trash for users with {permission}.trash. */
export const TrashButton = ({ resource, permission, visible = true }: { resource: string; permission: string; visible?: boolean }) => {
  const { t } = useTranslation();
  return useCan(permissionCode(permission, "trash")) && visible ? (
    <Button component={Link} to={`/${resource}/trash`} variant="outlined" startIcon={<DeleteSweepOutlined />}>
      {t("common.trash")}
    </Button>
  ) : null;
};
