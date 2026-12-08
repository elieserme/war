/**
 * Perfil: avatar, name, e-mail, current company/store, and assigned roles.
 */
import React from 'react';
import {StyleSheet, View} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Image, Text} from '../components';
import {useAuth} from '../hooks/useAuth';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {initials, roleLabel} from '../shared/labels';

export default function Profile() {
  const {t} = useTranslation();
  const {user, company, roles} = useAuth();
  const {store} = useStore();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {assets, colors, gradients, sizes} = useTheme();
  const avatar = user?.avatarThumbUrl ?? user?.avatarUrl;

  const rows: [string, string | undefined][] = [
    [t('profile.email'), user?.email],
    [t('profile.phone'), user?.phone ?? undefined],
    [t('profile.company'), company?.tradeName],
    [t('profile.store'), store?.name],
    [t('profile.roles'), roles.map(roleLabel).join(', ')],
    [t('profile.mfa'), user?.mfaEnabled ? t('profile.mfaOn') : t('profile.mfaOff')],
  ];
  const visibleRows = rows.filter(([, value]) => Boolean(value));

  return (
    <Block safe marginTop={sizes.md}>
      <Block
        scroll
        paddingHorizontal={sizes.s}
        showsVerticalScrollIndicator={false}
        contentContainerStyle={{paddingBottom: sizes.padding}}>
        <Block
          flex={0}
          gradient={['#864FFE', '#5B21B6', '#181D26']}
          start={[0, 0]}
          end={[1, 1]}
          padding={sizes.sm}
          paddingBottom={sizes.xl}
          radius={22}
          overflow="hidden">
          <View pointerEvents="none" style={[styles.ringLarge, {borderColor: 'rgba(255,255,255,0.12)'}]} />
          <View pointerEvents="none" style={[styles.ringSmall, {borderColor: 'rgba(255,255,255,0.16)'}]} />

          <Button row flex={0} shadow={false} justify="flex-start" onPress={() => navigation.goBack()}>
            <Image
              radius={0}
              width={10}
              height={18}
              color={colors.white}
              source={assets.arrow}
              transform={[{rotate: '180deg'}]}
            />
            <Text p white semibold marginLeft={sizes.s}>
              {t('profile.title')}
            </Text>
          </Button>
          <Block flex={0} align="center" marginVertical={sizes.sm}>
            {avatar ? (
              <Image
                width={72}
                height={72}
                radius={36}
                marginBottom={sizes.s + 4}
                source={{uri: avatar}}
                style={{borderWidth: 2, borderColor: 'rgba(255,255,255,0.45)'}}
              />
            ) : (
              <Block
                flex={0}
                width={72}
                height={72}
                radius={36}
                align="center"
                justify="center"
                marginBottom={sizes.s + 4}
                color="rgba(255,255,255,0.2)"
                style={{borderWidth: 2, borderColor: 'rgba(255,255,255,0.35)'}}>
                <Text h4 bold white>
                  {initials(user?.name)}
                </Text>
              </Block>
            )}
            <Text h5 bold center white>
              {user?.name}
            </Text>
            <Text size={14} center white opacity={0.85}>
              {company?.tradeName}
            </Text>
          </Block>
        </Block>

        <Block
          flex={0}
          radius={20}
          shadow
          marginTop={-sizes.l}
          marginHorizontal="6%"
          color={colors.card}
          style={{borderWidth: 1, borderColor: colors.border}}>
          <Block flex={0} radius={20} overflow="hidden" padding={sizes.sm + 4}>
            {visibleRows.map(([label, value], index) => (
              <Block
                key={label}
                flex={0}
                paddingVertical={sizes.s}
                style={
                  index < visibleRows.length - 1
                    ? {borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: colors.border}
                    : undefined
                }>
                <Text size={12} color={colors.muted}>
                  {label}
                </Text>
                <Text p semibold marginTop={2}>
                  {value}
                </Text>
              </Block>
            ))}
          </Block>
        </Block>

        <Block paddingHorizontal={sizes.sm} marginTop={sizes.m}>
          <Button gradient={gradients.primary} onPress={() => navigation.navigate('Settings')}>
            <Text white bold transform="uppercase">
              {t('profile.settings')}
            </Text>
          </Button>
        </Block>
      </Block>
    </Block>
  );
}

const styles = StyleSheet.create({
  ringLarge: {
    position: 'absolute',
    width: 160,
    height: 160,
    borderRadius: 80,
    borderWidth: 20,
    right: -34,
    top: -34,
  },
  ringSmall: {
    position: 'absolute',
    width: 66,
    height: 66,
    borderRadius: 33,
    borderWidth: 9,
    left: -14,
    bottom: 18,
  },
});
