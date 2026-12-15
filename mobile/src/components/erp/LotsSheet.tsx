/**
 * Os lotes ou números de série de uma linha (04 §6.3): typed or read by the camera, or picked from
 * the lots with stock in the store (the first to expire first). A lot takes the quantity that
 * leaves from it; a serial number is one unit. Without connection the list of the store is not
 * there: the code is typed or read.
 */
import React, {useState} from 'react';
import {ActivityIndicator, FlatList} from 'react-native';

import {Block, Button, Input, Modal, Text} from '..';
import ExpirationChip from './ExpirationChip';
import {useAvailableLots} from '../../api/lots';
import {useTheme, useTranslation} from '../../hooks';
import {formatQuantity, parseDecimal} from '../../shared/format';
import {addLot, lotQuantityIn, lotsProblem, lotsTotal, type LotLine, type Tracking} from '../../shared/lots';

export interface LotsTarget {
  key: string;
  productId: string;
  name: string;
  /** pt-BR text */
  quantity: string;
  tracking: Tracking;
  lots?: LotLine[];
}

export default function LotsSheet({
  line,
  storeId,
  onChange,
  onClose,
  onScan,
}: {
  line: LotsTarget | null;
  storeId: string | null;
  onChange: (key: string, lots: LotLine[]) => void;
  onClose: () => void;
  /** Reads a code with the camera (the screen closes the sheet and opens it again with the code) */
  onScan?: () => void;
}) {
  const {t} = useTranslation();
  const {colors, gradients, sizes} = useTheme();
  const [code, setCode] = useState('');
  const available = useAvailableLots(line?.productId, storeId, !!line);
  if (!line) return null;

  const serial = line.tracking === 'serial';
  const lots = line.lots ?? [];
  const quantity = Number(parseDecimal(line.quantity) ?? 0) || 0;
  const given = lotsTotal(lots, line.tracking);
  const problem = lotsProblem(line.tracking, line.quantity, lots);
  const set = (next: LotLine[]) => onChange(line.key, next);
  const chosen = new Set(lots.map((lot) => lot.code.trim().toUpperCase()));

  const typed = () => {
    if (!code.trim()) return;
    set(addLot(lots, code, line.tracking));
    setCode('');
  };

  return (
    <Modal visible onRequestClose={onClose}>
      <Text p white semibold numberOfLines={2} marginRight={sizes.xl}>
        {line.name}
      </Text>
      <Text size={13} color={problem ? colors.warning : colors.success} marginBottom={sizes.s}>
        {t(serial ? 'lots.serialProgress' : 'lots.lotProgress', {given: formatQuantity(given), quantity: formatQuantity(quantity)})}
      </Text>

      <Block row flex={0} align="center" marginBottom={sizes.s}>
        <Block marginRight={sizes.xs}>
          <Input
            value={code}
            placeholder={serial ? t('lots.serialPlaceholder') : t('lots.lotPlaceholder')}
            autoCapitalize="characters"
            autoCorrect={false}
            onChangeText={setCode}
            onSubmitEditing={typed}
            returnKeyType="done"
            accessibilityLabel={serial ? t('lots.serialPlaceholder') : t('lots.lotPlaceholder')}
          />
        </Block>
        <Button flex={0} shadow={false} paddingHorizontal={sizes.s} height={sizes.inputHeight} radius={10} color="rgba(255,255,255,0.12)" onPress={typed}>
          <Text white semibold>
            {t('lots.add')}
          </Text>
        </Button>
        {onScan ? (
          <Button flex={0} shadow={false} paddingHorizontal={sizes.s} height={sizes.inputHeight} radius={10} color="rgba(255,255,255,0.12)" marginLeft={sizes.xs} onPress={onScan}>
            <Text white semibold>
              {t('lots.scan')}
            </Text>
          </Button>
        ) : null}
      </Block>

      {lots.map((lot, index) => (
        <Block key={`${lot.code}-${index}`} row flex={0} align="center" marginBottom={sizes.xs}>
          <Text white semibold style={{flex: 1}} numberOfLines={1}>
            {lot.code}
          </Text>
          {serial ? null : (
            <Block flex={0} width={88} marginLeft={sizes.xs}>
              <Input
                value={lot.quantity}
                keyboardType="decimal-pad"
                onChangeText={(text) => set(lots.map((l, i) => (i === index ? {...l, quantity: text} : l)))}
                accessibilityLabel={t('cart.quantity')}
              />
            </Block>
          )}
          <Button flex={0} shadow={false} height={36} paddingHorizontal={sizes.s} onPress={() => set(lots.filter((_, i) => i !== index))}>
            <Text danger semibold>
              {t('cart.remove')}
            </Text>
          </Button>
        </Block>
      ))}
      {problem === 'repeated' ? (
        <Text size={12} color={colors.warning} marginBottom={sizes.xs}>
          {t('lots.repeated')}
        </Text>
      ) : null}

      <Text size={12} color="rgba(255,255,255,0.6)" marginTop={sizes.s} marginBottom={sizes.xs}>
        {t('lots.inStore')}
      </Text>
      <FlatList
        style={{maxHeight: sizes.height * 0.32}}
        data={available.data ?? []}
        keyExtractor={(lot) => lot.id}
        keyboardShouldPersistTaps="handled"
        renderItem={({item}) => {
          const here = lotQuantityIn(item, storeId);
          const picked = chosen.has(item.code.toUpperCase());
          return (
            <Button
              row
              shadow={false}
              justify="space-between"
              paddingHorizontal={sizes.sm}
              radius={12}
              color={picked ? 'rgba(255,255,255,0.16)' : 'rgba(255,255,255,0.06)'}
              marginBottom={sizes.xs}
              disabled={serial && picked}
              onPress={() => set(addLot(lots, item.code, line.tracking, serial ? 1 : Math.max(1, Math.min(here, quantity - given) || 1)))}>
              <Block>
                <Text white semibold numberOfLines={1}>
                  {item.code}
                  {picked ? ' ✓' : ''}
                </Text>
                <ExpirationChip date={item.expirationDate} />
              </Block>
              {serial ? null : (
                <Text white marginLeft={sizes.s}>
                  {formatQuantity(here)}
                </Text>
              )}
            </Button>
          );
        }}
        ListEmptyComponent={
          available.isPending ? (
            <ActivityIndicator color={String(colors.white)} />
          ) : (
            <Text white size={13}>
              {available.isError ? t('lots.offline') : t('lots.noneInStore')}
            </Text>
          )
        }
      />

      <Button gradient={gradients.primary} marginTop={sizes.sm} onPress={onClose}>
        <Text white bold transform="uppercase">
          {t('lots.done')}
        </Text>
      </Button>
    </Modal>
  );
}
