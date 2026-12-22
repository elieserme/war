import React, {useState} from 'react';
import {useQuery} from '@tanstack/react-query';
import {api, errorMessage, request} from '../api/client';
import {Block, Button, Input, Text} from '../components';
import Chips from '../components/erp/Chips';
import Notice from '../components/erp/Notice';
import {useTheme} from '../hooks';
import {useAuth} from '../hooks/useAuth';
import {formatCnpj} from '../shared/labels';
import {companyPayload, regimes, type CompanyGroup} from './companyForm';

export default function CompanyManager({disabled, onBusy}: {disabled: boolean; onBusy: (value: boolean) => void}) {
  const {company, user, reload, offline} = useAuth();
  const {sizes, gradients} = useTheme();
  const group = useQuery({
    queryKey: ['company-group', company?.id, user?.id],
    queryFn: () => api.get<CompanyGroup>('/companies'),
    enabled: !offline,
    retry: false,
  });
  const current = group.data?.companies.find(c => c.id === company?.id);
  const [mode, setMode] = useState<'new' | 'edit' | null>(null);
  const [legal, setLegal] = useState('');
  const [trade, setTrade] = useState('');
  const [cnpj, setCnpj] = useState('');
  const [regime, setRegime] = useState(regimes[0].value);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState('');
  const create = mode === 'new';

  function open(next: 'new' | 'edit') {
    setLegal(next === 'edit' ? current?.legalName ?? '' : '');
    setTrade(next === 'edit' ? current?.tradeName ?? '' : '');
    setCnpj('');
    setRegime(regimes[0].value);
    setMode(next);
    setError(null);
    setResult('');
  }

  async function save() {
    const body = companyPayload(create, cnpj, legal, trade, regime);
    if (!body) {
      setError('Confira o CNPJ, a razão social e o nome fantasia.');
      return;
    }
    onBusy(true);
    setError(null);
    try {
      if (create) await api.post('/companies', body);
      else await request('/companies/current/names', {method: 'PATCH', body});
      setMode(null);
      setResult(create ? 'Empresa cadastrada. Selecione-a na lista para entrar.' : 'Cadastro atualizado.');
      await Promise.all([reload(), group.refetch()]);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      onBusy(false);
    }
  }

  if (offline) return <Text gray>Conecte-se para gerenciar empresas.</Text>;
  if (group.isError) return (
    <Button disabled={disabled} onPress={() => void group.refetch()}><Text>Recarregar empresas da assinatura</Text></Button>
  );
  if (!current) return null;
  return (
    <Block card flex={0} padding={sizes.sm} marginBottom={sizes.m}>
      <Text bold>{current.tradeName}</Text>
      <Text gray>{formatCnpj(current.id)} · {current.billing ? 'Titular da assinatura' : 'Empresa vinculada'}</Text>
      <Notice message={error} />
      {result ? <Text marginTop={sizes.sm}>{result}</Text> : null}
      {mode ? (
        <Block flex={0} marginTop={sizes.sm}>
          <Text h5 bold>{create ? 'Nova empresa' : 'Editar empresa atual'}</Text>
          {create ? (
            <>
              <Text gray marginBottom={sizes.sm}>A loja inicial conta no limite da assinatura.</Text>
              <Input label="CNPJ" maxLength={18} autoCapitalize="characters" value={cnpj} onChangeText={setCnpj} />
            </>
          ) : null}
          <Input label="Razão social" maxLength={255} value={legal} onChangeText={setLegal} marginTop={sizes.sm} />
          <Input label="Nome fantasia" maxLength={255} value={trade} onChangeText={setTrade} marginTop={sizes.sm} />
          {create ? (
            <Block flex={0} marginTop={sizes.sm}>
              <Text>Regime tributário</Text>
              <Chips label="Regime tributário" options={regimes} value={regime} onChange={setRegime} />
            </Block>
          ) : null}
          <Button gradient={gradients.primary} marginTop={sizes.sm} disabled={disabled} onPress={() => void save()}>
            <Text white bold>{disabled ? 'Salvando…' : 'Salvar'}</Text>
          </Button>
          <Button disabled={disabled} onPress={() => {setMode(null); setError(null);}}><Text>Cancelar</Text></Button>
        </Block>
      ) : (
        <>
          {group.data?.canCreate ? <Button gradient={gradients.primary} marginTop={sizes.sm} disabled={disabled} onPress={() => open('new')}><Text white bold>Nova empresa</Text></Button> : null}
          {group.data?.canEdit ? <Button disabled={disabled} onPress={() => open('edit')}><Text>Editar empresa atual</Text></Button> : null}
        </>
      )}
    </Block>
  );
}
