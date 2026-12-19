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
import {prepare, terminal} from '../sync/signed';
import {apiHttp} from '../sync/http';
import {useStore} from '../hooks/useStore';
import {pickCertificate, type PickedFile} from '../lib/certificate';
import {CertificateError, openCertificate} from '../shared/certificate';
import {certificateInfo, forgetCertificate, keepCertificate, keptStation, unready} from '../sync/contingency';
import {formatDate} from '../shared/format';
import {documentLabel} from '../shared/html';

export default function Certificate() {
  const {t} = useTranslation();
  const {colors, gradients, sizes} = useTheme();
  const {company} = useAuth();
  const {db, wake, engine} = useSyncHandles();
  const {storeId} = useStore();
  const [fields, setFields] = useState<Record<string, string>>({});
  const queryClient = useQueryClient();
  const [file, setFile] = useState<PickedFile | null>(null);
  const [password, setPassword] = useState('');

  const state = useQuery({
    queryKey: ['nfce-contingency', company?.id, storeId],
    enabled: !!db,
    queryFn: async () => ({
      device: await engine?.deviceId(),
      setup: await terminal(db!),
      info: await certificateInfo(db!),
      station: await keptStation(db!),
      gap: await unready(db!, new Date()),
    }),
  });
  const refresh = () => queryClient.invalidateQueries({queryKey: ['nfce-contingency']});

  const setup = state.data?.setup;
  const labels = {series: 'UUID da série do aparelho', central: 'UUID da série central',
    name: 'Logradouro', number: 'Número', district: 'Bairro', city: 'Cidade', zip: 'CEP sem pontuação'};
  const values: Record<string, string> = {...setup?.address, series: setup?.profile.seriesId ?? '', central: setup?.central ?? '', ...fields};
  const activate = useMutation({
    mutationFn: async () => {
      if (!db || !storeId) throw new Error('Selecione o estabelecimento e aguarde a sincronização.');
      const value = (key: string) => (values[key] ?? '').trim();
      return prepare(db, apiHttp, storeId, value('series').toLowerCase(), value('central').toLowerCase(),
        {name: value('name'), number: value('number'), district: value('district'), city: value('city'), zip: value('zip'), municipality: ''});
    },
    onSuccess: () => {
      setFields({});
      refresh();
      Alert.alert('Perfil atualizado', 'Marque a emissão por venda em Configurações para usar a homologação.');
    },
  });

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
  const station = setup ? null : state.data?.station ?? null;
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
          {setup ? <Text>SP • Série {setup.profile.series} • {setup.count} produtos em {formatDate(setup.date)}</Text> : state.data?.gap ? <Notice tone="warning" message={state.data.gap} /> : (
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
      {db && state.data?.device ? (
        <Block card flex={0} padding={sizes.sm} marginTop={sizes.sm}>
          <Text semibold>NFC-e SP • Homologação com a API C#</Text>
          <Text size={13}>Cadastre uma série exclusiva com o identificador abaixo. Use o mesmo A1 da API e atualize o catálogo diariamente. Combine dinheiro com troco, Pix estático e cartões em maquininha independente. Confirme o recebimento antes de concluir.</Text>
          <Text selectable primary marginVertical={sizes.sm}>{state.data.device}</Text>
          {Object.entries(labels).map(([key, label]) => (
            <Input key={key} label={label} value={values[key] ?? ''} autoCapitalize="none" marginBottom={sizes.s}
              onChangeText={value => setFields(old => ({...old, [key]: value}))} />
          ))}
          <Notice message={activate.error?.message ?? null} />
          <Button outlined primary disabled={!info || activate.isPending} onPress={() => activate.mutate()}>
            <Text primary bold>{activate.isPending ? 'Atualizando…' : 'Ativar ou atualizar homologação'}</Text>
          </Button>
        </Block>
      ) : null}
    </Block>
  );
}
