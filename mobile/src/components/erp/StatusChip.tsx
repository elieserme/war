/** The status of a service order as a small colored pill label. */
import React from 'react';

import {Block, Text} from '..';
import {useTheme} from '../../hooks';
import type {ServiceOrderStatus} from '../../api/types';
import {STATUS_LABEL, STATUS_TONE} from '../../shared/serviceOrder';

export default function StatusChip({status}: {status: ServiceOrderStatus}) {
  const {colors, sizes} = useTheme();
  const color = String(colors[STATUS_TONE[status]] ?? colors.gray);
  return (
    <Block
      row
      flex={0}
      align="center"
      radius={999}
      paddingHorizontal={sizes.s + 2}
      paddingVertical={3}
      color={`${color}1A`}
      style={{borderWidth: 1, borderColor: `${color}40`}}>
      <Block flex={0} width={6} height={6} radius={3} color={color} marginRight={6} />
      <Text size={12} semibold color={color}>
        {STATUS_LABEL[status]}
      </Text>
    </Block>
  );
}
