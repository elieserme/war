/**
 * Certificado A1 (Configurações, fiscal.issue; 13 §4.6): the copy of the certificate of the company
 * that lets the phone issue the NFC-e of a sale kept without the internet, in contingência off-line
 * (sync/contingency.ts). The .pfx chosen in the files and its password are checked here (the private
 * key, the validity, the CNPJ of the company) and the key is kept in the local database, encrypted;
 * the next sync registers the phone as a PDV at the API (its series). The PDV is shown as the API
 * answered: the series, the environment and, when it cannot issue yet, why.
 */
import React, {useState} from 'react';
import {ActivityIndicator, Alert, StyleSheet} from 'react-native';
import {useMutation, useQuery, useQueryClient} from '@tanstack/react-query';

import {Block, Button, Input, Text} from '../components';
import Notice from '../components/erp/Notice';
import {useTheme, useTranslation} from '../hooks';
import {useAuth} from '../hooks/useAuth';
import {useSyncHandles} from '../sync/context';
import {pickCertificate, type PickedFile} from '../lib/certificate';
import {CertificateError, openCertificate} from '../shared/certificate';
import {certificateInfo, forgetCertificate, keepCertificate, keptStation, unready} from '../sync/contingency';
import {formatDate} from '../shared/format';
import {documentLabel} from '../shared/html';

export default function Certificate() {
  const {t} = useTranslation();
  const {colors, gradients, sizes} = useTheme();
  const {company} = useAuth();
  const {db, wake} = useSyncHandles();
  const queryClient = useQueryClient();
  const [file, setFile] = useState<PickedFile | null>(null);
  const [password, setPassword] = useState('');

  const state = useQuery({
    queryKey: ['nfce-contingency'],
    enabled: !!db,
    queryFn: async () => ({
      info: await certificateInfo(db!),
      station: await keptStation(db!),
      gap: await unready(db!, new Date()),
    }),
  });
  const refresh = () => queryClient.invalidateQueries({queryKey: ['nfce-contingency']});

  const pick = useMutation({
    mutationFn: pickCertificate,
    onSuccess: (picked) => picked && setFile(picked),
  });

  const keep = useMutation({
    mutationFn: async () => {
      if (!db || !file) return;
      // node-forge works for a while: the spinner first
      await new Promise((resolve) => setTimeout(resolve, 50));
      const opened = openCertificate(file.base64, password, company?.cnpj ?? '', new Date());
      await keepCertificate(db, opened);
    },
    onSuccess: () => {
      setFile(null);
      setPassword('');
      // The PDV is registered at the next sync
      wake();
      refresh();
      setTimeout(refresh, 3_000);
    },
  });

  const forget = () =>
    Alert.alert(t('certificate.forget'), t('certificate.forgetText'), [
      {text: t('common.cancel'), style: 'cancel'},
      {
        text: t('certificate.forgetConfirm'),
        style: 'destructive',
        onPress: () => void (db ? forgetCertificate(db).then(refresh) : undefined),
      },
    ]);

  const info = state.data?.info ?? null;
  const station = state.data?.station ?? null;
  const line = {borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: String(colors.border)};
  const keepError = keep.error instanceof CertificateError ? keep.error.message : keep.isError ? String((keep.error as Error).message) : null;

  return (
    <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled">
      <Text marginBottom={sizes.sm}>{t('certificate.intro')}</Text>
      {state.isPending && db ? <ActivityIndicator color={String(colors.primary)} /> : null}

      {info ? (
        <Block card flex={0} padding={sizes.sm} marginBottom={sizes.sm}>
          <Text size={12} gray semibold transform="uppercase" marginBottom={sizes.xs}>
            {t('certificate.kept')}
          </Text>
          <Text p semibold>
            {info.subject}
          </Text>
          <Text size={13} gray>
            {documentLabel(info.cnpj)}
          </Text>
          <Text size={13} gray>
            {t('certificate.validUntil', {date: formatDate(info.validUntil.slice(0, 10))})}
          </Text>
          {station ? (
            <Block flex={0} marginTop={sizes.s} paddingTop={sizes.s} style={line}>
              <Text size={13}>
                {t('certificate.station', {
                  series: station.series,
                  environment: t(`certificate.environment.${station.environment}`),
                  next: station.nextNumber,
                })}
              </Text>
            </Block>
          ) : null}
          {state.data?.gap ? <Notice tone="warning" message={state.data.gap} /> : (
            <Text size={13} success marginTop={sizes.xs}>
              {t('certificate.ready')}
            </Text>
          )}
          <Button outlined marginTop={sizes.sm} onPress={forget}>
            <Text danger bold transform="uppercase">
              {t('certificate.forget')}
            </Text>
          </Button>
        </Block>
      ) : null}

      <Block card flex={0} padding={sizes.sm}>
        <Text size={12} gray semibold transform="uppercase" marginBottom={sizes.xs}>
          {info ? t('certificate.replace') : t('certificate.keep')}
        </Text>
        <Button outlined primary disabled={pick.isPending} onPress={() => pick.mutate()}>
          <Text primary bold transform="uppercase" numberOfLines={1}>
            {file ? file.name : t('certificate.choose')}
          </Text>
        </Button>
        <Input
          secureTextEntry
          label={t('certificate.password')}
          autoCapitalize="none"
          autoComplete="off"
          marginTop={sizes.sm}
          marginBottom={sizes.sm}
          value={password}
          onChangeText={setPassword}
        />
        <Notice message={keepError ?? (pick.isError ? String((pick.error as Error).message) : null)} />
        <Button gradient={gradients.primary} disabled={!file || !password || keep.isPending} onPress={() => keep.mutate()}>
          {keep.isPending ? (
            <ActivityIndicator color={String(colors.white)} />
          ) : (
            <Text white bold transform="uppercase">
              {t('certificate.save')}
            </Text>
          )}
        </Button>
      </Block>
    </Block>
  );
}
