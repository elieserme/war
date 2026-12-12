/**
 * Trocar senha (07 §4, Configurações > Conta): the current password and the new one, twice.
 * POST /auth/change-password keeps this session and ends the others (the API's rules of a
 * password answer here as they are).
 */
import React, {useState} from 'react';
import {ActivityIndicator, Alert} from 'react-native';
import {useNavigation} from '@react-navigation/native';

import {Block, Button, Input, Text} from '../components';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';

export default function ChangePassword() {
  const {t} = useTranslation();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation();
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [again, setAgain] = useState('');
  const mismatch = again !== '' && again !== next;
  const ready = current !== '' && next !== '' && next === again;

  const change = useSubmit({
    mutationFn: () => api.post('/auth/change-password', {currentPassword: current, newPassword: next}),
    onSuccess: () => {
      Alert.alert(t('password.title'), t('password.done'));
      navigation.goBack();
    },
  });

  return (
    <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled">
      <Text marginBottom={sizes.sm}>{t('password.intro')}</Text>
      <Notice message={change.isError ? errorMessage(change.error) : mismatch ? t('password.mismatch') : null} />
      <Input
        secureTextEntry
        label={t('password.current')}
        autoCapitalize="none"
        autoComplete="current-password"
        textContentType="password"
        marginBottom={sizes.sm}
        value={current}
        onChangeText={setCurrent}
      />
      <Input
        secureTextEntry
        label={t('password.new')}
        autoCapitalize="none"
        autoComplete="new-password"
        textContentType="newPassword"
        marginBottom={sizes.sm}
        value={next}
        onChangeText={setNext}
      />
      <Input
        secureTextEntry
        label={t('password.again')}
        autoCapitalize="none"
        autoComplete="new-password"
        textContentType="newPassword"
        marginBottom={sizes.m}
        value={again}
        onChangeText={setAgain}
      />
      <Button gradient={gradients.primary} disabled={!ready || change.isPending} style={{opacity: ready ? 1 : 0.5}} onPress={() => change.mutate()}>
        {change.isPending ? (
          <ActivityIndicator color={String(colors.white)} />
        ) : (
          <Text white bold transform="uppercase">
            {t('password.submit')}
          </Text>
        )}
      </Button>
    </Block>
  );
}
