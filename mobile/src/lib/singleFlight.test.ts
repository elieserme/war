import {singleFlight} from './singleFlight';

const settle = () => new Promise<void>((resolve) => setImmediate(() => resolve()));

test('a second call while the first runs is ignored', async () => {
  const start = singleFlight();
  let finish!: () => void;
  const run = jest.fn(() => new Promise<void>((resolve) => (finish = () => resolve())));
  expect(start(run)).toBe(true);
  expect(start(run)).toBe(false);
  expect(run).toHaveBeenCalledTimes(1);
  finish();
  await settle();
  expect(start(run)).toBe(true);
  expect(run).toHaveBeenCalledTimes(2);
});

test('a failed call can be tried again', async () => {
  const start = singleFlight();
  expect(start(() => Promise.reject(new Error('no')))).toBe(true);
  await settle();
  expect(start(() => Promise.resolve())).toBe(true);
});
