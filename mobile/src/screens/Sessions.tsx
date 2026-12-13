/**
 * Sessões (07 §4, Configurações > Conta): where the account is signed in (GET /auth/sessions),
 * this device first; each other one can be ended (DELETE /auth/sessions/{familyId}).
 */
import React from 'react';
import {ActivityIndicator, Alert, Pressable} from 'react-native';
import {useQuery, useQueryClient} from '@tanstack/react-query';

import {Block, Text} from '../components';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import type {components} from '../api/openapi';
import {useAuth} from '../hooks/useAuth';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import {deviceOf} from '../shared/devices';
import {formatDateTime} from '../shared/format';

type Session = components['schemas']['SessionView'];

export default function Sessions() {
  const {t} = useTranslation();
  const {user} = useAuth();
  const {colors, sizes} = useTheme();
  const queryClient = useQueryClient();
  const query = useQuery({
    queryKey: ['auth', 'sessions', user?.id],
    queryFn: ({signal}) => api.get<Session[]>('/auth/sessions', undefined, {signal}),
  });
  const revoke = useSubmit({
    mutationFn: (familyId: string) => api.delete(`/auth/sessions/${familyId}`),
    onSuccess: () => queryClient.invalidateQueries({queryKey: ['auth', 'sessions']}),
  });
  const confirm = (session: Session) =>
    Alert.alert(t('sessions.end'), t('sessions.endText', {device: deviceOf(session.userAgent)}), [
      {text: t('common.cancel'), style: 'cancel'},
      {text: t('sessions.end'), style: 'destructive', onPress: () => revoke.mutate(session.familyId)},
    ]);

  const sessions = [...(query.data ?? [])].sort((a, b) => Number(b.current) - Number(a.current));
  return (
    <Block scroll padding={sizes.padding}>
      <Notice message={query.isError ? errorMessage(query.error) : revoke.isError ? errorMessage(revoke.error) : null} />
      {query.isPending ? <ActivityIndicator color={String(colors.primary)} /> : null}
      {sessions.map((session) => (
        <Block key={session.familyId} flex={0} card marginBottom={sizes.sm}>
          <Block row flex={0} justify="space-between" align="center">
            <Text semibold>
              {deviceOf(session.userAgent)} · {session.ip}
            </Text>
            {session.current ? (
              <Text size={12} primary semibold>
                {t('sessions.current')}
              </Text>
            ) : (
              <Pressable accessibilityRole="button" disabled={revoke.isPending} onPress={() => confirm(session)}>
                <Text size={13} danger semibold>
                  {t('sessions.end')}
                </Text>
              </Pressable>
            )}
          </Block>
          <Text size={12} gray>
            {session.companyName}
          </Text>
          <Text size={12} gray>
            {t('sessions.lastUsed', {when: formatDateTime(session.lastUsedAt)})}
          </Text>
        </Block>
      ))}
    </Block>
  );
}
