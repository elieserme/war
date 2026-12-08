/**
 * Desbloquear (07 §7): opening the app with a kept session and the biometrics turned on asks the
 * fingerprint or the face (or the PIN of the device) at once; passed, the session goes on. "Entrar
 * com a senha" forgets the kept session (the cart and the photos of the device stay).
 */
import React, {useCallback, useEffect, useState} from 'react';
import {ActivityIndicator} from 'react-native';

import {Button, Text} from '../components';
import AuthLayout from '../components/erp/AuthLayout';
import Notice from '../components/erp/Notice';
import {authenticate} from '../auth/biometrics';
import {useAuth} from '../hooks/useAuth';
import {useTheme, useTranslation} from '../hooks';

export default function Unlock() {
  const {t} = useTranslation();
  const {unlock, forgetLocked} = useAuth();
  const {colors, gradients, sizes} = useTheme();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);

  const tryUnlock = useCallback(async () => {
    setBusy(true);
    setFailed(false);
    if (await authenticate(t('unlock.prompt'), t('common.cancel'))) {
      await unlock();
      return;
    }
    setFailed(true);
    setBusy(false);
  }, [t, unlock]);

  // The prompt opens with the screen
  useEffect(() => {
    const timer = setTimeout(() => void tryUnlock(), 300);
    return () => clearTimeout(timer);
  }, [tryUnlock]);

  return (
    <AuthLayout title={t('unlock.title')} subtitle={t('unlock.subtitle')}>
      <Notice tone="warning" message={failed ? t('unlock.failed') : null} />
      <Button gradient={gradients.primary} marginVertical={sizes.s} disabled={busy} onPress={() => void tryUnlock()}>
        {busy ? (
          <ActivityIndicator color={String(colors.white)} />
        ) : (
          <Text bold white transform="uppercase">
            {t('unlock.submit')}
          </Text>
        )}
      </Button>
      <Button shadow={false} disabled={busy} onPress={() => void forgetLocked()}>
        <Text semibold primary center>
          {t('unlock.password')}
        </Text>
      </Button>
    </AuthLayout>
  );
}
