/**
 * The second step of a signin (02 §5.6): the code of the authenticator app or a recovery code for
 * the challenge, which lasts 5 minutes (past it, back to the password). After the signin and after
 * accepting an invitation with the password.
 */
import React, {useState} from 'react';

import {ApiError, errorMessage} from '../../api/client';
import type {MfaChallenge} from '../../api/types';
import {Button, Input, Text} from '..';
import Notice from './Notice';
import {useAuth} from '../../hooks/useAuth';
import {useTheme, useTranslation} from '../../hooks';
import {isMfaCode} from '../../shared/schemas';

export default function MfaStep({
  challenge,
  remember,
  onBack,
  onSuccess,
}: {
  challenge: MfaChallenge;
  remember: boolean;
  onBack: () => void;
  onSuccess?: () => void;
}) {
  const {t} = useTranslation();
  const {verifyMfa} = useAuth();
  const {gradients, sizes} = useTheme();
  const [recovery, setRecovery] = useState(false);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const ready = isMfaCode(code, recovery);

  async function submit() {
    if (!ready || busy) return;
    setBusy(true);
    setError(null);
    try {
      await verifyMfa(challenge.challenge, code, remember);
      onSuccess?.();
    } catch (e) {
      if (e instanceof ApiError && (e.code === 'token_expired' || e.code === 'token_invalid')) {
        onBack();
        return;
      }
      setError(e instanceof ApiError && e.code === 'invalid_code' ? t('auth.mfa.invalid') : errorMessage(e));
      setCode('');
      setBusy(false);
    }
  }

  return (
    <>
      <Text center marginBottom={sizes.m}>
        {recovery ? t('auth.mfa.recoverySubtitle') : t('auth.mfa.subtitle')}
      </Text>
      <Notice message={error} />
      <Input
        id="mfa-code"
        autoFocus
        label={recovery ? t('auth.mfa.recoveryCode') : t('auth.mfa.code')}
        autoCapitalize="none"
        autoComplete="one-time-code"
        textContentType="oneTimeCode"
        keyboardType={recovery ? 'default' : 'number-pad'}
        maxLength={recovery ? 11 : 6}
        placeholder={recovery ? 'xxxxx-xxxxx' : '000000'}
        marginBottom={sizes.m}
        value={code}
        onChangeText={(value) => setCode(recovery ? value : value.replace(/\D/g, ''))}
        returnKeyType="go"
        onSubmitEditing={submit}
      />
      <Button onPress={submit} marginVertical={sizes.s} gradient={gradients.primary} disabled={!ready || busy}>
        <Text bold white transform="uppercase">
          {busy ? t('common.wait') : t('auth.mfa.submit')}
        </Text>
      </Button>
      <Button
        shadow={false}
        onPress={() => {
          setRecovery(!recovery);
          setCode('');
          setError(null);
        }}>
        <Text semibold primary center>
          {recovery ? t('auth.mfa.useApp') : t('auth.mfa.useRecovery')}
        </Text>
      </Button>
      <Button shadow={false} onPress={onBack}>
        <Text gray center>
          {t('auth.mfa.back')}
        </Text>
      </Button>
    </>
  );
}
