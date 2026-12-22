/**
 * Escolher a empresa (07 §7): right after the signin of a user of several companies, and from
 * Configurações > Conta. Another company is POST /auth/switch-tenant (new tokens).
 */
import React, {useState} from 'react';
import {useNavigation} from '@react-navigation/native';
import {useSafeAreaInsets} from 'react-native-safe-area-context';

import {errorMessage} from '../api/client';
import {Block, Button, Text} from '../components';
import ChoiceItem from '../components/erp/ChoiceItem';
import CompanyManager from './CompanyManager';
import Notice from '../components/erp/Notice';
import {useAuth} from '../hooks/useAuth';
import {useTheme, useTranslation} from '../hooks';
import {formatCnpj, roleLabel} from '../shared/labels';
import {useSignOut, useSyncHandles} from '../hooks/useSync';
import {TerminalError} from '../sync/nfceXml';
import {hasUnsent} from '../sync/signed';

export default function SelectCompany() {
  const {t} = useTranslation();
  const {companies, company, choosingCompany, switchCompany} = useAuth();
  const signOut = useSignOut();
  const {db} = useSyncHandles();
  const navigation = useNavigation();
  const insets = useSafeAreaInsets();
  const {sizes} = useTheme();
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function choose(tenantId: string) {
    setBusy(tenantId);
    setError(null);
    try {
      const fromSettings = !choosingCompany;
      if (db && tenantId !== company?.id && await hasUnsent(db))
        throw new TerminalError('Sincronize as NFC-e pendentes antes de trocar de empresa.');
      await switchCompany(tenantId);
      if (fromSettings && navigation.canGoBack()) navigation.goBack();
    } catch (e) {
      setError(e instanceof TerminalError ? e.message : errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    // Before the app there is no header, and SafeAreaView does nothing on Android
    <Block paddingTop={choosingCompany ? insets.top : 0}>
      <Block scroll keyboardShouldPersistTaps="handled" padding={sizes.padding} contentContainerStyle={{paddingBottom: sizes.xxl}}>
        <Text h4 bold marginBottom={sizes.xs}>
          {t('choose.company.title')}
        </Text>
        <Text gray marginBottom={sizes.m}>{t('choose.company.subtitle')}</Text>
        <Notice message={error} />
        {!choosingCompany ? (
          <CompanyManager key={company?.id} disabled={busy !== null} onBusy={saving => setBusy(saving ? 'saving' : null)} />
        ) : null}
        {companies.map((item) => (
          <ChoiceItem
            key={item.tenantId}
            title={item.tradeName}
            subtitle={[formatCnpj(item.cnpj), item.roles.map(roleLabel).join(', ')].filter(Boolean).join(' · ')}
            current={item.tenantId === company?.id}
            disabled={busy !== null}
            onPress={() => choose(item.tenantId)}
          />
        ))}
        {choosingCompany ? (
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
