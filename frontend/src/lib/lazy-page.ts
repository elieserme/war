import { ComponentType, lazy } from 'react';

const RELOADED = 'decisao-chunk-reload';

/**
 * A page loaded when it is opened (a chunk of its own). After a deploy the chunks of the old
 * build are gone: the import fails once, and the page reloads to get the new build.
 */
// eslint-disable-next-line @typescript-eslint/no-explicit-any
export function lazyPage<T extends ComponentType<any>>(load: () => Promise<T>) {
  return lazy(() =>
    load()
      .then((component) => {
        sessionStorage.removeItem(RELOADED);
        return { default: component };
      })
      .catch((error) => {
        if (!sessionStorage.getItem(RELOADED)) {
          sessionStorage.setItem(RELOADED, '1');
          window.location.reload();
          return new Promise<never>(() => {});
        }
        throw error;
      }),
  );
}
