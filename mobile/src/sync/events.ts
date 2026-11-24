/**
 * GET /v1/sync/events (12 §3.3): a text/event-stream that tells which entities changed in the
 * company, so the app pulls at once instead of waiting for the timer. The fetch of expo/fetch
 * reads the body as a stream (the one of React Native does not).
 */
export interface StreamEvent {
  event: string;
  data: string;
}

/**
 * Splits the text read so far into the events it completes (a blank line ends one) and the rest,
 * to be joined to the next chunk. Comments (": ping") come as event "comment", so a silent
 * connection can be told from a live one.
 */
export function parseEvents(buffer: string): {events: StreamEvent[]; rest: string} {
  const events: StreamEvent[] = [];
  const text = buffer.replace(/\r\n?/g, '\n');
  let start = 0;
  for (let end = text.indexOf('\n\n'); end >= 0; end = text.indexOf('\n\n', start)) {
    const block = text.slice(start, end);
    start = end + 2;
    let event = 'message';
    const data: string[] = [];
    let comment = false;
    for (const line of block.split('\n')) {
      if (line.startsWith(':')) {
        comment = true;
      } else if (line.startsWith('event:')) {
        event = line.slice(6).trim();
      } else if (line.startsWith('data:')) {
        data.push(line.slice(5).replace(/^ /, ''));
      }
    }
    if (data.length) events.push({event, data: data.join('\n')});
    else if (comment) events.push({event: 'comment', data: ''});
  }
  return {events, rest: text.slice(start)};
}

/** The entities of an event change; empty for anything else */
export function changedEntities(event: StreamEvent): string[] {
  if (event.event !== 'change') return [];
  try {
    const parsed = JSON.parse(event.data) as {entities?: unknown};
    return Array.isArray(parsed.entities) ? parsed.entities.map(String) : [];
  } catch {
    return [];
  }
}

export interface StreamResponse {
  status: number;
  body: {getReader(): {read(): Promise<{done: boolean; value?: Uint8Array}>; cancel(): Promise<void>}} | null;
}

export type StreamFetch = (
  url: string,
  init: {headers: Record<string, string>; signal: AbortSignal},
) => Promise<StreamResponse>;

/**
 * Reads the stream until it ends, the signal aborts or nothing comes for the silence (the API
 * pings every 25 s): onEvent for each event, the status when the connection was refused.
 */
export async function readEvents(
  fetchStream: StreamFetch,
  url: string,
  token: string,
  signal: AbortSignal,
  onEvent: (event: StreamEvent) => void,
  silenceMs = 60_000,
): Promise<{status: number}> {
  const response = await fetchStream(url, {headers: {Accept: 'text/event-stream', Authorization: `Bearer ${token}`}, signal});
  if (response.status !== 200 || !response.body) return {status: response.status};
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  let timer: ReturnType<typeof setTimeout> | undefined;
  let rearm = () => {};
  // Resolves when nothing came for the silence: every chunk pushes it further
  const silent = new Promise<'silent'>((resolve) => {
    rearm = () => {
      clearTimeout(timer);
      timer = setTimeout(() => resolve('silent'), silenceMs);
    };
  });
  rearm();
  try {
    for (;;) {
      const next = await Promise.race([reader.read(), silent]);
      if (next === 'silent' || next.done) break;
      rearm();
      const parsed = parseEvents(buffer + decoder.decode(next.value, {stream: true}));
      buffer = parsed.rest;
      for (const event of parsed.events) onEvent(event);
    }
  } finally {
    clearTimeout(timer);
    reader.cancel().catch(() => undefined);
  }
  return {status: 200};
}
