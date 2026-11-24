/**
 * UUIDv7 (RFC 9562): 48 bits of the Unix time in milliseconds, then random bits. The ids of what
 * is made here (the sale, the order, the customer, the device) sort by time, as the API's.
 */
export type Random = (bytes: Uint8Array) => Uint8Array;

function defaultRandom(bytes: Uint8Array): Uint8Array {
  const webCrypto = (globalThis as {crypto?: {getRandomValues?: (b: Uint8Array) => Uint8Array}}).crypto;
  if (webCrypto?.getRandomValues) return webCrypto.getRandomValues(bytes);
  // Hermes has no Web Crypto: expo-crypto fills it
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const {getRandomValues} = require('expo-crypto') as {getRandomValues: (b: Uint8Array) => Uint8Array};
  return getRandomValues(bytes);
}

export function uuid7(now: number = Date.now(), random: Random = defaultRandom): string {
  const bytes = random(new Uint8Array(16));
  let time = Math.floor(now);
  for (let i = 5; i >= 0; i--) {
    bytes[i] = time % 256;
    time = Math.floor(time / 256);
  }
  bytes[6] = (bytes[6] & 0x0f) | 0x70;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
