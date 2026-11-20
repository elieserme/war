/**
 * The addresses of the app (07 §13), from the EXPO_PUBLIC_* variables of the build. In
 * development, EXPO_PUBLIC_API_URL points to the API on the machine (01 §8:
 * http://<ip-da-máquina>:8080/v1).
 */
const clean = (value: string | undefined, fallback: string) => (value || fallback).replace(/\/$/, '');

/** The Go API of decisao.net. */
export const API_URL = clean(process.env.EXPO_PUBLIC_API_URL, 'https://api.decisao.net/v1');

/** The web app: signup and what the app does not do. */
export const WEB_URL = clean(process.env.EXPO_PUBLIC_WEB_URL, 'https://app.decisao.net');

/** The website: terms of use and privacy policy. */
export const SITE_URL = clean(process.env.EXPO_PUBLIC_SITE_URL, 'https://new.decisao.net');

export const TERMS_URL = `${SITE_URL}/br/termos-condicoes.html`;
export const PRIVACY_URL = `${SITE_URL}/br/politica-privacidade.html`;
