/**
 * i18n (06 §3.7): react-intl with pt-BR as the only language for now (messages/pt-BR.json);
 * a second one is a new file in MESSAGES. t('id', values) reads a message; the dates and
 * numbers of the API are formatted by src/shared/format.ts in pt-BR.
 */
import { ReactNode, useCallback } from 'react';
import { IntlProvider, useIntl } from 'react-intl';
import ptBR from './messages/pt-BR.json';

export const LOCALE = 'pt-BR';

const MESSAGES: Record<string, Record<string, string>> = { 'pt-BR': ptBR };

export function I18nProvider({ children }: { children: ReactNode }) {
  return (
    <IntlProvider locale={LOCALE} defaultLocale={LOCALE} messages={MESSAGES[LOCALE]}>
      {children}
    </IntlProvider>
  );
}

export type MessageId = keyof typeof ptBR;
export type Translate = (id: MessageId, values?: Record<string, string | number>) => string;

/** The translate function of the components. */
export function useT(): Translate {
  const intl = useIntl();
  return useCallback(
    (id: MessageId, values?: Record<string, string | number>) => intl.formatMessage({ id }, values),
    [intl],
  );
}
