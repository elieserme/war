/** Sobre (07 §4): what the app is, and its versions, for the support. */
import React from 'react';
import {Linking} from 'react-native';
import Constants from 'expo-constants';

import {Block, Button, Text} from '../components';
import {API_URL, SITE_URL} from '../config';
import {useTheme, useTranslation} from '../hooks';

export default function About() {
  const {t} = useTranslation();
  const {gradients, sizes} = useTheme();

  const rows: [string, string | null | undefined][] = [
    [t('about.version'), Constants.expoConfig?.version ?? Constants.nativeAppVersion],
    [t('about.build'), Constants.nativeBuildVersion],
    [t('about.api'), API_URL],
  ];

  return (
    <Block scroll padding={sizes.padding} contentContainerStyle={{paddingBottom: sizes.padding * 1.5}}>
      <Block card flex={0} padding={sizes.sm} marginBottom={sizes.sm}>
        <Text p semibold marginBottom={sizes.sm}>
          {t('app.name')}
        </Text>
        <Text marginBottom={sizes.sm}>{t('about.text')}</Text>
        <Button gradient={gradients.primary} onPress={() => Linking.openURL(SITE_URL)}>
          <Text white semibold>
            {t('about.site')}
          </Text>
        </Button>
      </Block>
      <Block card flex={0} padding={sizes.sm}>
        <Text p semibold>
          {t('about.details')}
        </Text>
        {rows.map(([label, value]) => (
          <Block key={label} flex={0} row justify="space-between" marginTop={sizes.sm}>
            <Text>{label}</Text>
            <Text semibold>{value || '—'}</Text>
          </Block>
        ))}
      </Block>
    </Block>
  );
}
