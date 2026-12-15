/**
 * Entrar (07 §4 and §7, from the template's Login.tsx): e-mail, senha and "manter conectado";
 * with the second factor (02 §5.6), the code of the authenticator app or a recovery code. Also
 * Entrar com o Google / a Apple (02 §5.7), for an account that exists. No signup in the app:
 * "Criar conta" opens the web.
 */
import React, {useState} from 'react';
import {Linking} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {errorMessage} from '../api/client';
import type {MfaChallenge} from '../api/types';
import {Block, Button, Checkbox, Input, Text} from '../components';
import AuthLayout from '../components/erp/AuthLayout';
import Notice from '../components/erp/Notice';
import {WEB_URL} from '../config';
import {useAuth} from '../hooks/useAuth';
import {useTheme, useTranslation} from '../hooks';
import type {AuthStackParams} from '../navigation/types';
import {signInSchema} from '../shared/schemas';
import MfaStep from '../components/erp/MfaStep';
import SocialButtons from '../components/erp/SocialButtons';
import type {SocialToken} from '../auth/social';

export default function SignIn() {
  const {t} = useTranslation();
  const {endedBy} = useAuth();
  const [challenge, setChallenge] = useState<MfaChallenge | null>(null);
  const [remember, setRemember] = useState(true);

  return (
    <AuthLayout
      title={challenge ? t('auth.mfa.title') : t('auth.signin.title')}
      subtitle={challenge ? undefined : t('auth.signin.subtitle')}>
      {challenge ? (
        <MfaStep challenge={challenge} remember={remember} onBack={() => setChallenge(null)} />
      ) : (
        <PasswordStep
          expired={endedBy === 'expired'}
          remember={remember}
          setRemember={setRemember}
          onChallenge={setChallenge}
        />
      )}
    </AuthLayout>
  );
}

function PasswordStep({
  expired,
  remember,
  setRemember,
  onChallenge,
}: {
  expired: boolean;
  remember: boolean;
  setRemember: (value: boolean) => void;
  onChallenge: (challenge: MfaChallenge) => void;
}) {
  const {t} = useTranslation();
  const {signIn, signInWithSocial} = useAuth();
  const navigation = useNavigation<StackNavigationProp<AuthStackParams>>();
  const {gradients, sizes} = useTheme();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const valid = signInSchema.safeParse({email, password}).success;

  async function submit() {
    const parsed = signInSchema.safeParse({email, password});
    if (!parsed.success) {
      setError(parsed.error.issues[0]?.message ?? null);
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const challenge = await signIn(parsed.data.email, password, remember);
      if (challenge) onChallenge(challenge);
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  }

  async function social(token: SocialToken) {
    setBusy(true);
    setError(null);
    try {
      const challenge = await signInWithSocial(token, remember);
      if (challenge) onChallenge(challenge);
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  }

  return (
    <>
      <Notice tone="warning" message={expired && !error ? t('auth.signin.expired') : null} />
      <Notice message={error} />
      <Input
        id="signin-email"
        label={t('auth.fields.email')}
        autoCapitalize="none"
        autoComplete="email"
        textContentType="username"
        keyboardType="email-address"
        marginBottom={sizes.sm}
        placeholder={t('auth.fields.emailPlaceholder')}
        value={email}
        onChangeText={setEmail}
      />
      <Input
        id="signin-password"
        secureTextEntry
        label={t('auth.fields.password')}
        autoCapitalize="none"
        autoComplete="current-password"
        textContentType="password"
        marginBottom={sizes.sm}
        placeholder={t('auth.fields.passwordPlaceholder')}
        value={password}
        onChangeText={setPassword}
        returnKeyType="go"
        onSubmitEditing={submit}
      />
      <Block row flex={0} align="center" marginBottom={sizes.sm}>
        <Checkbox marginRight={sizes.s + 4} checked={remember} onPress={setRemember} />
        <Text size={14} onPress={() => setRemember(!remember)}>{t('auth.signin.remember')}</Text>
      </Block>
      <Button
        onPress={submit}
        marginTop={sizes.xs}
        marginBottom={sizes.s}
        gradient={gradients.primary}
        disabled={!valid || busy}>
        <Text bold white transform="uppercase">
          {busy ? t('common.wait') : t('auth.signin.submit')}
        </Text>
      </Button>
      <SocialButtons disabled={busy} onToken={social} onError={(e) => setError(errorMessage(e))} />
      <Button shadow={false} onPress={() => navigation.navigate('ForgotPassword', {email})}>
        <Text size={14} semibold primary>
          {t('auth.signin.forgot')}
        </Text>
      </Button>
      <Block row flex={0} justify="center" marginTop={sizes.xs}>
        <Text size={14} gray>{t('auth.signin.noAccount')} </Text>
        <Text size={14} semibold primary onPress={() => Linking.openURL(`${WEB_URL}/auth/signup`)}>
          {t('auth.signin.signup')}
        </Text>
      </Block>
    </>
  );
}
