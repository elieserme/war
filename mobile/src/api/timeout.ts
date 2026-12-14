/**
 * fetch with a time limit. React Native on Android sets no timeout of its own (OkHttp with 0), so
 * a socket that stalls would never settle: the sync, the refresh of the token and the start of
 * the app would wait for it forever. Past the limit the request is aborted and it is a
 * NetworkError, as with no connection; an abort of the caller (init.signal) stays an AbortError.
 */
import {NetworkError} from './errors';

/** A JSON request */
export const REQUEST_TIMEOUT_MS = 30_000;
/** An upload (the photo of a service order on a slow network) */
export const UPLOAD_TIMEOUT_MS = 120_000;

export async function fetchWithTimeout(url: string, init: RequestInit = {}, ms = REQUEST_TIMEOUT_MS): Promise<Response> {
  const controller = new AbortController();
  const outer = init.signal ?? null;
  const forward = () => controller.abort();
  if (outer?.aborted) controller.abort();
  else outer?.addEventListener('abort', forward);
  let timedOut = false;
  const timer = setTimeout(() => {
    timedOut = true;
    controller.abort();
  }, ms);
  try {
    // React Native's fetch settles when the whole body arrived, so the limit covers the body too
    return await fetch(url, {...init, signal: controller.signal});
  } catch (error) {
    if (timedOut) throw new NetworkError();
    throw error;
  } finally {
    clearTimeout(timer);
    outer?.removeEventListener('abort', forward);
  }
}
