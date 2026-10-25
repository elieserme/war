import type { AccessControlProvider } from "@refinedev/core";

import { currentPermissions } from "./authProvider";
import { MENU_PERMISSIONS } from "./resources";

/**
 * Hides the entries of the menu the user cannot open (05 §6): the sider asks "list" for
 * each one. The buttons of the screens check their own permissions (useCan).
 */
export const accessControlProvider: AccessControlProvider = {
  can: async ({ resource, action }) => {
    const required = resource ? MENU_PERMISSIONS[resource] : undefined;
    if (action !== "list" || !required) {
      return { can: true };
    }
    const granted = await currentPermissions();
    return { can: granted.includes("*") || required.some((permission) => granted.includes(permission)) };
  },
  options: {
    buttons: { enableAccessControl: false, hideIfUnauthorized: false },
    // Another user may sign in on the same page
    queryOptions: { staleTime: 0 },
  },
};
