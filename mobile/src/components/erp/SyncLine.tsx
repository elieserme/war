/**
 * The state of the sync in one line (13 §5.4), as the desktop's bar (12 §5.1): synced at HH:MM,
 * syncing, offline with the time of the data, the items waiting and the refused ones.
 */
import React from 'react';

import {Text} from '..';
import {useTheme, useTranslation} from '../../hooks';
import type {SyncState} from '../../sync/service';
import {syncSummary} from '../../sync/summary';

export default function SyncLine({state}: {state: SyncState | null}) {
  const {t} = useTranslation();
  const {colors} = useTheme();
  if (!state) return null;
  const {text, tone} = syncSummary(state, t);
  if (!text) return null;
  return (
    <Text size={12} semibold color={String(colors[tone] ?? colors.gray)} numberOfLines={2}>
      {text}
    </Text>
  );
}
