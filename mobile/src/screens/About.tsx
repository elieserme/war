/** Sobre: what the app is, and its versions, for support. */
import React from 'react';
import {Linking, StyleSheet} from 'react-native';
import Constants from 'expo-constants';

import {Block, Button, Image, Text} from '../components';
import {API_URL, SITE_URL} from '../config';
import {useTheme, useTranslation} from '../hooks';

export default function About() {
  const {t} = useTranslation();
  const {assets, colors, gradients, sizes} = useTheme();

  const rows: [string, string | null | undefined][] = [
    [t('about.version'), Constants.expoConfig?.version ?? Constants.nativeAppVersion],
    [t('about.build'), Constants.nativeBuildVersion],
    [t('about.api'), API_URL],
  ];

  return (
    <Block scroll padding={sizes.padding} contentContainerStyle={{paddingBottom: sizes.xxl}}>
      <Block card flex={0} padding={sizes.sm + 4} marginBottom={sizes.sm + 2}>
        <Block row flex={0} align="center" marginBottom={sizes.sm}>
          <Block
            flex={0}
            width={40}
            height={40}
            radius={12}
            align="center"
            justify="center"
            gradient={gradients.primary}
            marginRight={sizes.s + 4}>
            <Image source={assets.logo} color={colors.white} width={22} height={22} radius={0} />
          </Block>
          <Text h5 bold>
            {t('app.name')}
          </Text>
        </Block>
        <Text color={colors.muted} marginBottom={sizes.m}>
          {t('about.text')}
        </Text>
        <Button gradient={gradients.primary} onPress={() => Linking.openURL(SITE_URL)}>
          <Text white bold>
            {t('about.site')}
          </Text>
        </Button>
      </Block>
      <Block card flex={0} padding={sizes.sm + 4}>
        <Text p semibold marginBottom={sizes.s}>
          {t('about.details')}
        </Text>
        {rows.map(([label, value], index) => (
          <Block
            key={label}
            flex={0}
            row
            justify="space-between"
            align="center"
            paddingVertical={sizes.s + 2}
            style={
              index < rows.length - 1
                ? {borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: String(colors.border)}
                : undefined
            }>
            <Text color={colors.muted}>{label}</Text>
            <Text semibold style={{flexShrink: 1, textAlign: 'right'}} marginLeft={sizes.sm}>
              {value || '—'}
            </Text>
          </Block>
        ))}
      </Block>
    </Block>
  );
}
