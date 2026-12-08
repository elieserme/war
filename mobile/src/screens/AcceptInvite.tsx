/**
 * Aceitar convite (07 §4 and §7, from the template's Register.tsx), opened by the link of the
 * e-mail: the company and the e-mail of the invitation, then, like the web, a name and a password
 * for a new account, the password of an existing one, or just the button when signed in with its
 * e-mail. An account with the second factor asks its code. The session starts kept.
 */
import React, {useEffect, useState} from 'react';
import {ActivityIndicator} from 'react-native';

import {ApiError, errorMessage} from '../api/client';
import type {InvitationPreview, MfaChallenge} from '../api/types';
import {Block, Button, Input, Text} from '../components';
import AuthLayout from '../components/erp/AuthLayout';
import MfaStep from '../components/erp/MfaStep';
import Notice from '../components/erp/Notice';
import {useAuth} from '../hooks/useAuth';
import {useTheme, useTranslation} from '../hooks';
import {formatDateTime} from '../shared/format';
import {passwordSchema} from '../shared/schemas';

type Mode = 'new' | 'signedIn' | 'password';

export default function AcceptInvite({token, onClose}: {token: string; onClose: () => void}) {
  const {t} = useTranslation();
  const {status, user, previewInvitation, acceptInvitation} = useAuth();
  const {colors, gradients, sizes} = useTheme();

  const [preview, setPreview] = useState<InvitationPreview | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    previewInvitation(token)
      .then((data) => alive && setPreview(data))
      .catch((e) => alive && setLoadError(e instanceof ApiError && e.status === 404 ? t('invite.invalid') : errorMessage(e)));
    return () => {
      alive = false;
    };
  }, [token, previewInvitation, t]);

  const [name, setName] = useState('');
  const [password, setPassword] = useState('');
  const [confirmation, setConfirmation] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [challenge, setChallenge] = useState<MfaChallenge | null>(null);

  if (loadError) {
    return (
      <AuthLayout title={t('invite.unavailable')}>
        <Notice message={loadError} />
        <Button gradient={gradients.primary} onPress={onClose}>
          <Text white bold transform="uppercase">
            {t('invite.close')}
          </Text>
        </Button>
      </AuthLayout>
    );
  }
  if (!preview) {
    return (
      <Block justify="center" align="center">
        <ActivityIndicator color={String(colors.primary)} />
      </Block>
    );
  }

  const mode: Mode = !preview.hasAccount
    ? 'new'
    : status === 'signedIn' && user?.email.toLowerCase() === preview.email.toLowerCase()
      ? 'signedIn'
      : 'password';

  if (challenge) {
    return (
      <AuthLayout title={t('auth.mfa.title')}>
        <MfaStep challenge={challenge} remember onBack={() => setChallenge(null)} onSuccess={onClose} />
      </AuthLayout>
    );
  }

  const strength = mode === 'new' ? passwordSchema.safeParse(password) : null;
  const problem =
    mode === 'new'
      ? !name.trim()
        ? t('invite.nameRequired')
        : strength && !strength.success
          ? strength.error.issues[0]?.message
          : password !== confirmation
            ? t('invite.mismatch')
            : null
      : mode === 'password' && !password
        ? t('invite.passwordRequired')
        : null;

  async function submit() {
    if (problem || busy) return;
    setBusy(true);
    setError(null);
    try {
      const mfa = await acceptInvitation(token, mode === 'new' ? {name: name.trim(), password} : mode === 'password' ? {password} : {});
      if (mfa) {
        setChallenge(mfa);
        setBusy(false);
        return;
      }
      onClose();
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  }

  return (
    <AuthLayout title={t('invite.title')} subtitle={t('invite.subtitle', {company: preview.companyName})}>
      <Block card flex={0} marginBottom={sizes.sm}>
        <Text p semibold>
          {preview.companyName}
        </Text>
        <Text size={13} marginTop={2}>{preview.email}</Text>
        <Text size={12} gray marginTop={4}>
          {t('invite.expires', {date: formatDateTime(preview.expiresAt)})}
        </Text>
      </Block>
      <Notice message={error} />
      {mode === 'new' ? (
        <>
          <Input label={t('invite.name')} autoComplete="name" autoCapitalize="words" marginBottom={sizes.sm} value={name} onChangeText={setName} />
          <Input
            secureTextEntry
            label={t('invite.createPassword')}
            autoCapitalize="none"
            autoComplete="new-password"
            textContentType="newPassword"
            marginBottom={sizes.sm}
            value={password}
            onChangeText={setPassword}
          />
          <Input
            secureTextEntry
            label={t('invite.confirmation')}
            autoCapitalize="none"
            autoComplete="new-password"
            textContentType="newPassword"
            marginBottom={sizes.sm}
            value={confirmation}
            onChangeText={setConfirmation}
            returnKeyType="go"
            onSubmitEditing={submit}
          />
        </>
      ) : mode === 'password' ? (
        <>
          <Text marginBottom={sizes.sm}>{t('invite.hasAccount', {email: preview.email})}</Text>
          <Input
            secureTextEntry
            label={t('auth.fields.password')}
            autoCapitalize="none"
            autoComplete="current-password"
            textContentType="password"
            marginBottom={sizes.sm}
            value={password}
            onChangeText={setPassword}
            returnKeyType="go"
            onSubmitEditing={submit}
          />
        </>
      ) : (
        <Text marginBottom={sizes.sm}>{t('invite.signedIn', {email: preview.email})}</Text>
      )}
      {problem && (password || name || confirmation) ? (
        <Text size={12} danger marginBottom={sizes.s}>
          {problem}
        </Text>
      ) : null}
      <Button onPress={submit} marginTop={sizes.xs} marginBottom={sizes.s} gradient={gradients.primary} disabled={!!problem || busy} style={{opacity: problem ? 0.5 : 1}}>
        <Text bold white transform="uppercase">
          {busy ? t('common.wait') : t('invite.accept')}
        </Text>
      </Button>
      <Button shadow={false} onPress={onClose}>
        <Text gray center>
          {t('invite.later')}
        </Text>
      </Button>
    </AuthLayout>
  );
}
