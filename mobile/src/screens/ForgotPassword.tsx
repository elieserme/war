/**
 * Esqueci a senha (07 §4): only the e-mail → POST /auth/recover-password. The answer is the same
 * whether the account exists or not (02 §5.3); the link of the e-mail opens the web, where the
 * new password is made.
 */
import React, {useState} from 'react';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';

import {errorMessage} from '../api/client';
import {Button, Input, Text} from '../components';
import AuthLayout from '../components/erp/AuthLayout';
import Notice from '../components/erp/Notice';
import {useAuth} from '../hooks/useAuth';
import {useTheme, useTranslation} from '../hooks';
import type {AuthStackParams} from '../navigation/types';
import {emailSchema} from '../shared/schemas';

export default function ForgotPassword() {
  const {t} = useTranslation();
  const {requestPasswordReset} = useAuth();
  const navigation = useNavigation();
  const route = useRoute<RouteProp<AuthStackParams, 'ForgotPassword'>>();
  const {gradients, sizes} = useTheme();
  const [email, setEmail] = useState(route.params?.email ?? '');
  const [sentTo, setSentTo] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const valid = emailSchema.safeParse(email).success;

  async function submit() {
    const parsed = emailSchema.safeParse(email);
    if (!parsed.success || busy) return;
    setBusy(true);
    setError(null);
    try {
      await requestPasswordReset(parsed.data);
      setSentTo(parsed.data);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (sentTo) {
    return (
      <AuthLayout title={t('auth.reset.checkEmail.title')} onBack={() => navigation.goBack()}>
        <Text p center marginBottom={sizes.sm}>
          {t('auth.reset.checkEmail.toEmail', {email: sentTo})}
        </Text>
        <Text center gray marginBottom={sizes.sm}>
          {t('auth.reset.checkEmail.hint')}
        </Text>
        <Button gradient={gradients.primary} marginVertical={sizes.s} onPress={() => navigation.goBack()}>
          <Text bold white transform="uppercase">
            {t('auth.backToSignin')}
          </Text>
        </Button>
        <Button shadow={false} onPress={() => setSentTo(null)}>
          <Text semibold primary center>
            {t('auth.reset.checkEmail.again')}
          </Text>
        </Button>
      </AuthLayout>
    );
  }

  return (
    <AuthLayout title={t('auth.reset.title')} subtitle={t('auth.reset.subtitle')} onBack={() => navigation.goBack()}>
      <Notice message={error} />
      <Input
        id="reset-email"
        label={t('auth.fields.email')}
        autoCapitalize="none"
        autoComplete="email"
        keyboardType="email-address"
        marginBottom={sizes.sm}
        placeholder={t('auth.fields.emailPlaceholder')}
        value={email}
        onChangeText={setEmail}
        returnKeyType="send"
        onSubmitEditing={submit}
      />
      <Button onPress={submit} marginVertical={sizes.s} gradient={gradients.primary} disabled={!valid || busy}>
        <Text bold white transform="uppercase">
          {busy ? t('common.wait') : t('auth.reset.submit')}
        </Text>
      </Button>
    </AuthLayout>
  );
}
