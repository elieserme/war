import {uuid7} from '../sync/uuid7';

export interface ResendId {
  /** The id to send the content with: the last one while the content is the same */
  of: (content: unknown) => string;
  /** After it was saved: the next one, even if equal, is another record */
  clear: () => void;
}

/**
 * The id of the app of what is being sent: tried again because the answer was lost, the same
 * content keeps its id and the API answers the record it already has. Other content gets a new
 * id, as the API answers the first record of an id and ignores what came after.
 */
export function resendId(make: () => string = () => uuid7()): ResendId {
  let last: {content: string; id: string} | null = null;
  return {
    of: (content) => {
      const text = JSON.stringify(content);
      if (last?.content !== text) last = {content: text, id: make()};
      return last.id;
    },
    clear: () => {
      last = null;
    },
  };
}
