/**
 * The invitation link that opened the app, or arrived while it was open (07 §7): its token until
 * the invitation is accepted or put aside.
 */
import {useCallback, useEffect, useState} from 'react';
import {Linking} from 'react-native';

import {inviteTokenOf} from '../shared/invite';

export function useInviteLink(): [string | null, () => void] {
  const [token, setToken] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    Linking.getInitialURL()
      .then((url) => {
        const found = inviteTokenOf(url);
        if (alive && found) setToken(found);
      })
      .catch(() => undefined);
    const subscription = Linking.addEventListener('url', ({url}) => {
      const found = inviteTokenOf(url);
      if (found) setToken(found);
    });
    return () => {
      alive = false;
      subscription.remove();
    };
  }, []);
  const clear = useCallback(() => setToken(null), []);
  return [token, clear];
}
