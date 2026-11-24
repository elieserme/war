import {pushToken} from './push';

jest.mock('expo-constants', () => ({expoConfig: {extra: {}}}));
jest.mock('expo-notifications', () => ({getExpoPushTokenAsync: jest.fn()}));

test('without the EAS project there is no push token', async () => {
  expect(await pushToken()).toBeNull();
});
