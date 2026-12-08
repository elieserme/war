/**
 * Escolher a loja (07 §7): sales, cash and service orders happen in one store. Before the app
 * when the user sees several and none is chosen; and from Configurações > Conta.
 */
import React from 'react';
import {useNavigation} from '@react-navigation/native';
import {useSafeAreaInsets} from 'react-native-safe-area-context';

import {errorMessage} from '../api/client';
import {Block, Button, Text} from '../components';
import ChoiceItem from '../components/erp/ChoiceItem';
import Notice from '../components/erp/Notice';
import {useAuth} from '../hooks/useAuth';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import {formatCnpj} from '../shared/labels';
import {useSignOut} from '../hooks/useSync';

export default function SelectStore() {
  const {t} = useTranslation();
  const {company} = useAuth();
  const signOut = useSignOut();
  const {stores, storeId, setStoreId, choosing, error, retry} = useStore();
  const navigation = useNavigation();
  const insets = useSafeAreaInsets();
  const {gradients, sizes} = useTheme();

  return (
    // Before the app there is no header, and SafeAreaView does nothing on Android
    <Block paddingTop={choosing ? insets.top : 0}>
      <Block scroll padding={sizes.padding} contentContainerStyle={{paddingBottom: sizes.xxl}}>
        <Text h4 bold marginBottom={sizes.xs}>
          {t('choose.store.title')}
        </Text>
        <Text gray marginBottom={sizes.m}>{t('choose.store.subtitle', {company: company?.tradeName ?? ''})}</Text>
        {error ? (
          <>
            <Notice message={errorMessage(error)} />
            <Button gradient={gradients.primary} onPress={retry}>
              <Text white bold transform="uppercase">
                {t('common.retry')}
              </Text>
            </Button>
          </>
        ) : null}
        {stores.map((store) => (
          <ChoiceItem
            key={store.id}
            title={store.name}
            subtitle={store.cnpj ? formatCnpj(store.cnpj) : undefined}
            current={store.id === storeId}
            onPress={() => {
              const fromSettings = !choosing;
              setStoreId(store.id);
              if (fromSettings && navigation.canGoBack()) navigation.goBack();
            }}
          />
        ))}
        {choosing ? (
          <Button marginTop={sizes.sm} onPress={() => signOut()}>
            <Text gray center>
              {t('menu.signOut')}
            </Text>
          </Button>
        ) : null}
      </Block>
    </Block>
  );
}
