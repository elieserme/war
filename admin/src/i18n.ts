import type { I18nProvider } from "@refinedev/core";
import i18n from "i18next";
import { initReactI18next } from "react-i18next";

import { ptBR } from "./locales/pt-BR";

/** Idioma do painel (05 §3): pt-BR, também usado na formatação de datas. */
export const LOCALE = "pt-BR";

void i18n.use(initReactI18next).init({
  resources: { [LOCALE]: { translation: ptBR } },
  lng: LOCALE,
  fallbackLng: LOCALE,
  // The resources are inline: ready right away, so i18n.t works at module load
  initAsync: false,
  // React already escapes the text it renders
  interpolation: { escapeValue: false },
});

export { i18n };

/**
 * i18nProvider do refine sobre o i18next. O refine passa às vezes o texto padrão no
 * lugar das opções (translate(key, "Default")), e às vezes como terceiro argumento.
 */
export const i18nProvider: I18nProvider = {
  translate: (key: string, options?: unknown, defaultMessage?: string) => {
    const fallback = typeof options === "string" ? options : defaultMessage;
    const values = options && typeof options === "object" ? (options as Record<string, unknown>) : {};
    return i18n.t(key, { ...values, defaultValue: fallback ?? key });
  },
  changeLocale: (locale: string) => i18n.changeLanguage(locale),
  getLocale: () => i18n.language,
};
