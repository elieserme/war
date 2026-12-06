/**
 * Configurações (07 §4, from the template's Settings.tsx). Preferências: dark mode and the unlock
 * by biometrics (07 §7: with "manter conectado" and biometrics on the device). Conta: change of
 * company and store, signing out (here or on every device). Privacidade: the terms and the policy
 * of the site, and Sobre. The template's payment section is gone; notifications and the second
 * factor come with their phases (v1.1).
 */
import React, {useEffect, useState} from 'react';
import {Alert, ImageSourcePropType, Linking} from 'react-native';
import {useNavigation} from '@react-navigation/native';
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

export default function Settings() {
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {isDark, handleIsDark} = useData();
  const {t} = useTranslation();
  const {companies, company} = useAuth();
  const signOut = useSignOut();
  const {stores, store} = useStore();
  const {assets, sizes} = useTheme();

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
        <Block row flex={0} align="center" justify="space-between" marginBottom={sizes.s}>
          <Text>{t('settings.preferences.darkMode')}</Text>
          <Switch checked={isDark} onPress={(checked) => handleIsDark(checked)} />
        </Block>
        {biometrics?.available ? (
          <Block flex={0} marginBottom={sizes.s}>
            <Block row flex={0} align="center" justify="space-between">
              <Text>{t('settings.preferences.biometrics')}</Text>
              {remembered ? <Switch checked={biometrics.enabled} onPress={(checked) => void toggleBiometrics(checked)} /> : null}
            </Block>
            {!remembered ? (
              <Text size={12} gray>
                {t('settings.preferences.biometricsHint')}
              </Text>
            ) : null}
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
        <Row label={t('settings.account.signOut')} onPress={() => confirmSignOut(false)} />
        <Row label={t('settings.account.signOutAll')} onPress={() => confirmSignOut(true)} />
      </Section>

      <Section icon={assets.document} title={t('settings.privacy.title')} subtitle={t('settings.privacy.subtitle')}>
        <Row label={t('settings.privacy.terms')} onPress={() => Linking.openURL(TERMS_URL)} />
        <Row label={t('settings.privacy.privacy')} onPress={() => Linking.openURL(PRIVACY_URL)} />
        <Row label={t('settings.privacy.about')} onPress={() => navigation.navigate('About')} />
      </Section>
    </Block>
  );
}

function Section({icon, title, subtitle, children}: {icon: ImageSourcePropType; title: string; subtitle: string; children: React.ReactNode}) {
  const {colors, gradients, sizes} = useTheme();
  return (
    <Block card flex={0} padding={sizes.sm} marginBottom={sizes.sm}>
      <Block row flex={0} align="center" marginBottom={sizes.s}>
        <Block
          flex={0}
          align="center"
          justify="center"
          radius={sizes.s}
          width={sizes.md}
          height={sizes.md}
          marginRight={sizes.s}
          gradient={gradients.primary}>
          <Image source={icon} color={colors.white} radius={0} />
        </Block>
        {/* Two tight lines (18 and 16, not the 22 of the text), about as tall as the icon and
            centered on it */}
        <Block>
          <Text semibold lineHeight={18}>
            {title}
          </Text>
          <Text size={12} lineHeight={16}>
            {subtitle}
          </Text>
        </Block>
      </Block>
      {children}
    </Block>
  );
}

function Row({label, value, onPress}: {label: string; value?: string; onPress: () => void}) {
  const {assets, colors, sizes} = useTheme();
  return (
    <Button row align="center" justify="space-between" onPress={onPress} accessibilityRole="button">
      <Text>{label}</Text>
      <Block row flex={0} align="center">
        {value ? (
          <Text size={12} gray marginRight={sizes.s} numberOfLines={1}>
            {value}
          </Text>
        ) : null}
        <Image source={assets.arrow} color={colors.icon} radius={0} height={18} width={10} />
      </Block>
    </Button>
  );
}
