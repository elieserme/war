/**
 * Runs one call at a time: while one is running, the others are ignored. A button is disabled
 * only on the next render, so two quick taps reach the handler before it.
 */
export function singleFlight(): (run: () => Promise<unknown>) => boolean {
  let running = false;
  return (run) => {
    if (running) return false;
    running = true;
    const done = () => {
      running = false;
    };
    run().then(done, done);
    return true;
  };
}
