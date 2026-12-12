/** The lock on the way back from the background (07 §7). */

/** Back from the background after this long, a session with the biometrics locks again */
export const RELOCK_AFTER_MS = 5 * 60 * 1000;

/** Whether the time away locks again: long enough, and a session kept behind the biometrics. */
export function shouldRelock(awayMs: number, biometrics: boolean): boolean {
  return biometrics && awayMs >= RELOCK_AFTER_MS;
}
