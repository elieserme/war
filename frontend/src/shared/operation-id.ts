/** UUIDv7 with the timestamp and random bits shared by offline-capable forms. */
export function operationId() {
  const stamp = Date.now().toString(16).padStart(12, '0');
  return (
    stamp.slice(0, 8) +
    '-' +
    stamp.slice(8) +
    '-7' +
    crypto.randomUUID().slice(15)
  );
}
