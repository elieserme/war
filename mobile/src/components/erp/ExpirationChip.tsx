/** The expiration of a lot as a small pill: expired (danger), in 30 days (warning) or the day. */
import React from 'react';

import {Block, Text} from '..';
import {useTheme, useTranslation} from '../../hooks';
import {formatDate} from '../../shared/format';
import {expirationState} from '../../shared/lots';

export default function ExpirationChip({date}: {date: string | null | undefined}) {
  const {t} = useTranslation();
  const {colors, sizes} = useTheme();
  const state = expirationState(date);
  if (!state) return null;
  const color = String(state === 'expired' ? colors.danger : state === 'soon' ? colors.warning : colors.success);
  const label = state === 'expired' ? t('lots.expired', {date: formatDate(date)}) : t('lots.expires', {date: formatDate(date)});
  return (
    <Block flex={0} radius={999} paddingHorizontal={sizes.s} paddingVertical={2} color={`${color}1A`} style={{borderWidth: 1, borderColor: `${color}40`, alignSelf: 'flex-start'}}>
      <Text size={11} semibold color={color}>
        {label}
      </Text>
    </Block>
  );
}
