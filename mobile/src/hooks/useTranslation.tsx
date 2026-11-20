/**
 * The texts of the app (07 §2.2), with the template's i18n-js and useTranslation(): pt-BR only,
 * like the web, so there is no language to pick.
 */
import {I18n} from 'i18n-js';
import React, {useCallback, useContext} from 'react';

import translations from '../constants/translations/';
import {ITranslate} from '../constants/types';

const LOCALE = 'pt-BR';

const i18n = new I18n(translations);
i18n.defaultLocale = LOCALE;
i18n.locale = LOCALE;

export const TranslationContext = React.createContext({});

export const TranslationProvider = ({children}: {children: React.ReactNode}) => {
  const t = useCallback((scope: string | string[], options?: object) => i18n.translate(scope, options), []);

  const contextValue = {t, locale: LOCALE, setLocale: () => {}, translate: t};

  return <TranslationContext.Provider value={contextValue}>{children}</TranslationContext.Provider>;
};

/*
 * useTranslation hook based on i18n-js
 * Source: https://github.com/fnando/i18n-js
 */
export const useTranslation = () => useContext(TranslationContext) as ITranslate;
