import {inviteTokenOf} from './invite';

test('the token of the link of the e-mail and of the scheme of the app', () => {
  expect(inviteTokenOf('https://app.decisao.net/auth/accept-invite?token=abc123')).toBe('abc123');
  expect(inviteTokenOf('decisao://accept-invite?token=a%2Bb')).toBe('a+b');
  expect(inviteTokenOf('decisao://accept-invite?utm=x&token=t1#top')).toBe('t1');
  expect(inviteTokenOf('https://app.decisao.net/auth/reset-password?token=abc')).toBeNull();
  expect(inviteTokenOf('https://evil.example/auth/accept-invite?token=abc123')).toBeNull();
  expect(inviteTokenOf('decisao://accept-invite')).toBeNull();
  expect(inviteTokenOf(null)).toBeNull();
});
