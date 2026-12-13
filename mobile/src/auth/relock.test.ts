import {RELOCK_AFTER_MS, shouldRelock} from './relock';

describe('the lock on the way back from the background', () => {
  it('locks after a long time away, with the biometrics on', () => {
    expect(shouldRelock(RELOCK_AFTER_MS, true)).toBe(true);
    expect(shouldRelock(RELOCK_AFTER_MS * 3, true)).toBe(true);
  });
  it('does not lock a quick trip (the camera, the share sheet) nor without the biometrics', () => {
    expect(shouldRelock(30_000, true)).toBe(false);
    expect(shouldRelock(RELOCK_AFTER_MS * 3, false)).toBe(false);
  });
});
