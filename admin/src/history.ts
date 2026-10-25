import { useGetIdentity } from "@refinedev/core";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";

import { type Identity, can } from "./authProvider";
import { request } from "./dataProvider";
import { LOCALE } from "./i18n";

/** One Envers revision of a record (GET /{resource}/{id}/revisions, /trash). */
export interface Revision<T> {
  revision: number;
  timestamp: string;
  userId: string | null;
  type: "create" | "update" | "delete";
  data: T;
}

/**
 * The permission of an action on a resource: "{prefix}.{action}" (04 §2.1), or the
 * permission itself when the resource has a single one for everything ("stock.transfer").
 */
export const permissionCode = (permission: string, action: string): string =>
  permission.includes(".") ? permission : `${permission}.${action}`;

/** Whether the signed-in user has the permission (04 §1), e.g. "colors.audit". */
export function useCan(permission: string): boolean {
  const { data: identity } = useGetIdentity<Identity>();
  return can(identity, permission);
}

interface Member {
  user: { id: string; name: string };
}

const MEMBERS_PAGE = 100;
let names: Promise<Map<string, string>> | null = null;

// The members of the company, read once: revisions only carry the user id
export function loadNames(): Promise<Map<string, string>> {
  names ??= (async () => {
    const map = new Map<string, string>();
    for (let page = 0; ; page++) {
      const members = await request<Member[]>(`/users?page=${page}&size=${MEMBERS_PAGE}`);
      members.forEach((member) => map.set(member.user.id, member.user.name));
      if (members.length < MEMBERS_PAGE) {
        return map;
      }
    }
  })().catch(() => {
    names = null;
    return new Map<string, string>();
  });
  return names;
}

/**
 * Name of the user behind a revision. Without users.read only the signed-in user
 * is known; anyone else shows as "Outro usuário".
 */
export function useUserName(): (userId: string | null) => string {
  const { t } = useTranslation();
  const { data: identity } = useGetIdentity<Identity>();
  const canReadUsers = can(identity, "users.read");
  const [members, setMembers] = useState<Map<string, string>>(new Map());

  useEffect(() => {
    if (canReadUsers) {
      void loadNames().then(setMembers);
    }
  }, [canReadUsers]);

  return (userId) => {
    if (!userId) return t("history.system");
    if (userId === identity?.id) return identity.name;
    return members.get(userId) ?? t("history.anotherUser");
  };
}

/** The members of the company (id → name), for the user pickers; empty without users.read. */
export function useMembers(): Map<string, string> {
  const canReadUsers = useCan("users.read");
  const [members, setMembers] = useState<Map<string, string>>(new Map());
  useEffect(() => {
    if (canReadUsers) {
      void loadNames().then(setMembers);
    }
  }, [canReadUsers]);
  return members;
}

/** A field value as text: nested lists (brand.models) by their names. */
export function formatValue(value: unknown): string {
  if (value === null || value === undefined || value === "") return "—";
  if (Array.isArray(value)) {
    return value.length === 0
      ? "—"
      : value
          .map((item) => (item && typeof item === "object" && "name" in item ? String(item.name) : formatValue(item)))
          .join(", ");
  }
  if (typeof value === "object") return JSON.stringify(value);
  return String(value);
}

export const formatTimestamp = (timestamp: string): string =>
  new Date(timestamp).toLocaleString(LOCALE, { dateStyle: "medium", timeStyle: "short" });
