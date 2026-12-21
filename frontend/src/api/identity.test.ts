import { expect, it } from 'vitest';
import {storePreference, visibleStores} from './identity';

it('limits cached rows to the explicit grants of the active session', () => {
  const rows = [{id: 'first'}, {id: 'second'}];
  expect(visibleStores(rows, ['first'])).toEqual([rows[0]]);
  expect(visibleStores(rows, ['second'])).toEqual([rows[1]]);
  expect(visibleStores(rows, [])).toEqual([]);
  expect(visibleStores(rows, undefined)).toEqual([]);
  expect(visibleStores(rows, ['unknown'])).toEqual([]);
});

it('does not share a store preference between operators or companies', () => {
  expect(storePreference('u1', 'c1')).not.toBe(storePreference('u2', 'c1'));
  expect(storePreference('u1', 'c1')).not.toBe(storePreference('u1', 'c2'));
  expect(storePreference(undefined, 'c1')).toBeUndefined();
});
