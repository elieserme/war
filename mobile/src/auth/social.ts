/**
 * The sign in with Google and with Apple (02 §5.7), optional: the e-mail and password always work.
 * The native sheet of the provider gives an ID token, which goes to the API (POST /auth/social).
 * Google shows when the build has EXPO_PUBLIC_GOOGLE_WEB_CLIENT_ID (the ID token is issued to the
 * web client, which the API has in GOOGLE_CLIENT_IDS; iOS also needs
 * EXPO_PUBLIC_GOOGLE_IOS_CLIENT_ID, app.config.js); Apple only on iOS, with the bundle id in the
 * API's APPLE_CLIENT_IDS. The native modules load only when used (Expo Go and the tests lack them).
 */
import {Platform} from 'react-native';
import * as Crypto from 'expo-crypto';

export type SocialProvider = 'google' | 'apple';

/** The ID token of the provider, with the nonce asked for it */
export interface SocialToken {
  provider: SocialProvider;
  idToken: string;
  nonce?: string;
}

const googleWebClientId = process.env.EXPO_PUBLIC_GOOGLE_WEB_CLIENT_ID?.trim() ?? '';
const googleIosClientId = process.env.EXPO_PUBLIC_GOOGLE_IOS_CLIENT_ID?.trim() ?? '';

/** Whether this build offers Google */
export const googleAvailable = Boolean(googleWebClientId) && (Platform.OS !== 'ios' || Boolean(googleIosClientId));

type GoogleModule = typeof import('@react-native-google-signin/google-signin');
type AppleModule = typeof import('expo-apple-authentication');

let configured = false;

function google(): GoogleModule {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const module = require('@react-native-google-signin/google-signin') as GoogleModule;
  if (!configured) {
    module.GoogleSignin.configure({webClientId: googleWebClientId, iosClientId: googleIosClientId || undefined});
    configured = true;
  }
  return module;
}

/** The Apple module, for its native button too */
export function apple(): AppleModule {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('expo-apple-authentication') as AppleModule;
}

/** Whether the device offers Sign in with Apple (iOS 13+) */
export async function appleAvailable(): Promise<boolean> {
  if (Platform.OS !== 'ios') return false;
  try {
    return await apple().isAvailableAsync();
  } catch {
    return false;
  }
}

/** The Google sheet; null when the person closes it. */
export async function googleToken(): Promise<SocialToken | null> {
  const {GoogleSignin, isErrorWithCode, statusCodes} = google();
  try {
    await GoogleSignin.hasPlayServices({showPlayServicesUpdateDialog: true});
    // Each signin asks for the account again (no silent reuse of the last one)
    await GoogleSignin.signOut().catch(() => null);
    const response = await GoogleSignin.signIn();
    if (response.type !== 'success') return null;
    const idToken = response.data.idToken;
    if (!idToken) throw new Error('O Google não devolveu o token de identidade.');
    return {provider: 'google', idToken};
  } catch (error) {
    if (isErrorWithCode(error) && (error.code === statusCodes.SIGN_IN_CANCELLED || error.code === statusCodes.IN_PROGRESS)) return null;
    throw error;
  }
}

/**
 * The Apple sheet; null when the person closes it. Apple gets the SHA-256 of the nonce and puts it
 * in the token; the API gets the nonce itself and compares its hash.
 */
export async function appleToken(): Promise<SocialToken | null> {
  const module = apple();
  const nonce = Crypto.randomUUID();
  const hashed = await Crypto.digestStringAsync(Crypto.CryptoDigestAlgorithm.SHA256, nonce);
  try {
    const credential = await module.signInAsync({
      requestedScopes: [module.AppleAuthenticationScope.EMAIL],
      nonce: hashed,
    });
    if (!credential.identityToken) throw new Error('A Apple não devolveu o token de identidade.');
    return {provider: 'apple', idToken: credential.identityToken, nonce};
  } catch (error) {
    if ((error as {code?: string}).code === 'ERR_REQUEST_CANCELED') return null;
    throw error;
  }
}
