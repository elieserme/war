/**
 * Configurações (07 §4, from the template's Settings.tsx). Preferências: dark mode and the unlock
 * by biometrics (07 §7: with "manter conectado" and biometrics on the device), and, with fiscal.issue,
 * the NFC-e of each sale (13 §4.5) and the certificate A1 of its contingência off-line (13 §4.6). Conta: change of
 * company and store, signing out (here or on every device). Privacidade: the terms and the policy
 * of the site, and Sobre. The template's payment section is gone; notifications and the second
 * factor come with their phases (v1.1).
 */
import React, {useEffect, useState} from 'react';
import {Alert, ImageSourcePropType, Linking, StyleSheet} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import {useQuery, useQueryClient} from '@tanstack/react-query';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Image, Switch, Text} from '../components';
import {authenticate, biometricsAvailable, biometricsEnabled, setBiometricsEnabled} from '../auth/biometrics';
import {isRemembered} from '../auth/session';
import {PRIVACY_URL, TERMS_URL} from '../config';
import {useAuth} from '../hooks/useAuth';
import {useStore} from '../hooks/useStore';
import {useData, useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {useSignOut} from '../hooks/useSync';
import {nfceAuto, setNfceAuto} from '../lib/nfcePreference';

export default function Settings() {
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {isDark, handleIsDark} = useData();
  const {t} = useTranslation();
  const {companies, company, can} = useAuth();
  const queryClient = useQueryClient();
  const nfce = useQuery({queryKey: ['nfce-auto'], queryFn: nfceAuto});
  const toggleNfce = async (on: boolean) => {
    await setNfceAuto(on);
    queryClient.setQueryData(['nfce-auto'], on);
  };
  const signOut = useSignOut();
  const {stores, store} = useStore();
  const {assets, colors, sizes} = useTheme();

  // null while unknown; false without biometrics on the device
  const [biometrics, setBiometrics] = useState<{available: boolean; enabled: boolean} | null>(null);
  useEffect(() => {
    let alive = true;
    Promise.all([biometricsAvailable(), biometricsEnabled()]).then(([available, enabled]) => alive && setBiometrics({available, enabled}));
    return () => {
      alive = false;
    };
  }, []);
  const toggleBiometrics = async (enabled: boolean) => {
    if (enabled && !(await authenticate(t('settings.preferences.biometricsConfirm'), t('common.cancel')))) return;
    await setBiometricsEnabled(enabled);
    setBiometrics((current) => (current ? {...current, enabled} : current));
  };
  const remembered = isRemembered();

  const confirmSignOut = (allDevices: boolean) =>
    Alert.alert(
      allDevices ? t('settings.account.signOutAll') : t('settings.account.signOut'),
      allDevices ? t('settings.account.signOutAllText') : t('settings.account.signOutText'),
      [
        {text: t('common.cancel'), style: 'cancel'},
        {text: t('settings.account.confirm'), style: 'destructive', onPress: () => void signOut(allDevices)},
      ],
    );

  return (
    <Block scroll padding={sizes.padding} showsVerticalScrollIndicator={false} contentContainerStyle={{paddingBottom: sizes.xxl}}>
      <Section icon={assets.settings} title={t('settings.preferences.title')} subtitle={t('settings.preferences.subtitle')}>
        <Block row flex={0} align="center" justify="space-between" paddingVertical={sizes.s}>
          <Text p>{t('settings.preferences.darkMode')}</Text>
          <Switch checked={isDark} onPress={(checked) => handleIsDark(checked)} />
        </Block>
        {biometrics?.available ? (
          <Block flex={0} paddingTop={sizes.s} style={{borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: String(colors.border)}}>
            <Block row flex={0} align="center" justify="space-between" paddingVertical={sizes.xs}>
              <Text p>{t('settings.preferences.biometrics')}</Text>
              {remembered ? <Switch checked={biometrics.enabled} onPress={(checked) => void toggleBiometrics(checked)} /> : null}
            </Block>
            {!remembered ? (
              <Text size={12} gray marginTop={4}>
                {t('settings.preferences.biometricsHint')}
              </Text>
            ) : null}
          </Block>
        ) : null}
        {can('fiscal.issue') ? (
          <Block flex={0} paddingTop={sizes.s} style={{borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: String(colors.border)}}>
            <Block row flex={0} align="center" justify="space-between" paddingVertical={sizes.xs}>
              <Text p>{t('settings.preferences.nfce')}</Text>
              <Switch checked={nfce.data === true} onPress={(checked) => void toggleNfce(checked)} />
            </Block>
            <Text size={12} gray marginTop={4}>
              {t('settings.preferences.nfceHint')}
            </Text>
            <Row label={t('settings.preferences.certificate')} last onPress={() => navigation.navigate('Certificate')} />
          </Block>
        ) : null}
      </Section>

      <Section icon={assets.profile} title={t('settings.account.title')} subtitle={t('settings.account.subtitle')}>
        {companies.length > 1 ? (
          <Row label={t('settings.account.company')} value={company?.tradeName} onPress={() => navigation.navigate('SelectCompany')} />
        ) : null}
        {stores.length > 1 ? (
          <Row label={t('settings.account.store')} value={store?.name} onPress={() => navigation.navigate('SelectStore')} />
        ) : null}
        <Row label={t('settings.account.password')} onPress={() => navigation.navigate('ChangePassword')} />
        <Row label={t('settings.account.sessions')} onPress={() => navigation.navigate('Sessions')} />
        <Row label={t('settings.account.signOut')} onPress={() => confirmSignOut(false)} />
        <Row label={t('settings.account.signOutAll')} danger last onPress={() => confirmSignOut(true)} />
      </Section>

      <Section icon={assets.document} title={t('settings.privacy.title')} subtitle={t('settings.privacy.subtitle')}>
        <Row label={t('settings.privacy.terms')} onPress={() => Linking.openURL(TERMS_URL)} />
        <Row label={t('settings.privacy.privacy')} onPress={() => Linking.openURL(PRIVACY_URL)} />
        <Row label={t('settings.privacy.about')} last onPress={() => navigation.navigate('About')} />
      </Section>
    </Block>
  );
}

function Section({icon, title, subtitle, children}: {icon: ImageSourcePropType; title: string; subtitle: string; children: React.ReactNode}) {
  const {colors, gradients, sizes} = useTheme();
  return (
    <Block card flex={0} padding={sizes.sm + 2} marginBottom={sizes.sm + 2}>
      <Block
        row
        flex={0}
        align="center"
        paddingBottom={sizes.s + 4}
        marginBottom={sizes.xs}
        style={{borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: String(colors.border)}}>
        <Block
          flex={0}
          align="center"
          justify="center"
          radius={10}
          width={36}
          height={36}
          marginRight={sizes.s + 4}
          gradient={gradients.primary}>
          <Image source={icon} color={colors.white} radius={0} width={16} height={16} />
        </Block>
        <Block>
          <Text p semibold>
            {title}
          </Text>
          <Text size={12} color={colors.muted}>
            {subtitle}
          </Text>
        </Block>
      </Block>
      {children}
    </Block>
  );
}

function Row({label, value, danger, last, onPress}: {label: string; value?: string; danger?: boolean; last?: boolean; onPress: () => void}) {
  const {assets, colors, sizes} = useTheme();
  return (
    <Button
      row
      shadow={false}
      align="center"
      justify="space-between"
      height={46}
      radius={0}
      style={last ? undefined : {borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: String(colors.border)}}
      onPress={onPress}
      accessibilityRole="button">
      <Text p color={danger ? colors.danger : colors.text}>
        {label}
      </Text>
      <Block row flex={0} align="center" style={{maxWidth: '50%'}}>
        {value ? (
          <Text size={13} color={colors.muted} marginRight={sizes.s} numberOfLines={1}>
            {value}
          </Text>
        ) : null}
        <Image source={assets.arrow} color={colors.icon} radius={0} height={15} width={8} />
      </Block>
    </Button>
  );
}
