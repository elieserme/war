import {resendId} from './resendId';

function counter() {
  let n = 0;
  return () => `id${++n}`;
}

test('the same content tried again keeps its id', () => {
  const ids = resendId(counter());
  expect(ids.of({total: '10.00'})).toBe('id1');
  expect(ids.of({total: '10.00'})).toBe('id1');
});

test('changed content gets another id', () => {
  const ids = resendId(counter());
  expect(ids.of({total: '10.00'})).toBe('id1');
  expect(ids.of({total: '12.00'})).toBe('id2');
});

test('after it was saved, equal content is another record', () => {
  const ids = resendId(counter());
  expect(ids.of({total: '10.00'})).toBe('id1');
  ids.clear();
  expect(ids.of({total: '10.00'})).toBe('id2');
});
