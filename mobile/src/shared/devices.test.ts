import {deviceOf} from './devices';

describe('the device of a session', () => {
  it('names the app, the browsers and the desktop', () => {
    expect(deviceOf('okhttp/4.12.0')).toBe('App');
    expect(deviceOf('Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/131.0 Safari/537.36')).toBe('Chrome');
    expect(deviceOf('Mozilla/5.0 ... Chrome/131.0 Safari/537.36 Edg/131.0')).toBe('Edge');
    expect(deviceOf('Mozilla/5.0 (Macintosh) AppleWebKit/605 Version/18 Safari/605')).toBe('Safari');
    expect(deviceOf('')).toBe('—');
    expect(deviceOf(null)).toBe('—');
  });
});
