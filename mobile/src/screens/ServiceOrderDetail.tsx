/**
 * Detalhe da OS (07 §10.3): the status and its next steps (diagnosis, approval of the customer,
 * the service, waiting for a part, complete, deliver, cancel), the customer, the equipments, the
 * defect, the answers of the questionnaire of the opening, the parts and services, the photos (taken here go through the queue of the device, 07
 * §10.5) and the history. The receipt (entry, or delivery once delivered) goes to the share sheet.
 * Without connection it shows what the device kept, and the changes wait for the connection.
 */
import React, {useState} from 'react';
import {ActivityIndicator, Alert, Linking, RefreshControl, ScrollView} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useMutation, useQueryClient} from '@tanstack/react-query';

import {Block, Button, Image, Input, Modal, Text} from '../components';
import Chips from '../components/erp/Chips';
import Notice from '../components/erp/Notice';
import OfflineNotice from '../components/erp/OfflineNotice';
import StatusChip from '../components/erp/StatusChip';
import {api, errorMessage, NetworkError} from '../api/client';
import {shareServiceOrderReceipt, useAttachments, useCacheServiceOrder, useMembers, usePartnerNames, useServiceOrder} from '../api/serviceOrders';
import type {ServiceOrder, ServiceOrderStatus} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {usePhotoQueue} from '../hooks/usePhotoQueue';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import {pickPhotos} from '../lib/pickPhotos';
import {lotLines, lotsSummary} from '../shared/lots';
import type {AppStackParams} from '../navigation/types';
import {formatDateTime, formatMoney, formatPhone, formatQuantity, toNumber} from '../shared/format';
import {APPROVAL_CHANNELS, EDITABLE, LOCATION_LABEL, nextSteps, PRIORITY_LABEL, STATUS_LABEL, type Step} from '../shared/serviceOrder';
import {useOffline, useSyncHandles} from '../sync/context';

export default function ServiceOrderDetail() {
  const {t} = useTranslation();
  const noConnection = useOffline();
  const {can} = useAuth();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {id, done} = useRoute<RouteProp<AppStackParams, 'ServiceOrder'>>().params;
  const queryClient = useQueryClient();
  const queue = usePhotoQueue();

  const query = useServiceOrder(id);
  const order = query.data;
  // Opened here without connection and not sent yet (13 §4.3)
  const provisional = !!(order as {provisional?: boolean} | undefined)?.provisional;
  const attachments = useAttachments(id, !!order && !provisional);
  const {db, engine} = useSyncHandles();
  const {company} = useAuth();
  const names = usePartnerNames([order?.customerId]);
  const members = useMembers();
  const technician = members.data?.find((m) => m.user.id === order?.technicianId)?.user.name;
  const queued = queue.waiting.filter((photo) => photo.orderId === id);

  const [approving, setApproving] = useState(false);
  const [approval, setApproval] = useState({approved: true, approvedByName: '', channel: 'presencial'});
  const [cancelling, setCancelling] = useState(false);
  const [reason, setReason] = useState('');

  const cacheOrder = useCacheServiceOrder();
  const refresh = () => {
    queryClient.invalidateQueries({queryKey: ['service-orders']});
  };
  const action = useSubmit({
    mutationFn: ({path, body}: {path: string; body: unknown}) => api.post<ServiceOrder>(`/service-orders/${id}/${path}`, body),
    onSuccess: async (updated) => {
      await cacheOrder(updated);
      setApproving(false);
      setCancelling(false);
    },
  });
  const share = useMutation({
    mutationFn: async () => {
      const waiting = engine ? (await engine.items(0)).some((item) => item.entity_id === id && item.kind === 'service_order') : false;
      const local = db ? {db, waiting, fallback: {name: company?.tradeName ?? '', document: company?.cnpj ?? ''}} : undefined;
      return shareServiceOrderReceipt(id, t('order.shareReceipt'), local);
    },
  });
  const remove = useMutation({
    mutationFn: (attachmentId: string) => api.delete(`/service-orders/${id}/attachments/${attachmentId}`),
    onSuccess: () => queryClient.invalidateQueries({queryKey: ['service-orders', 'one', id, 'attachments']}),
  });

  if (!order) {
    return (
      <Block justify="center" align="center" padding={sizes.padding}>
        {query.isError ? <Notice message={errorMessage(query.error)} /> : <ActivityIndicator color={String(colors.primary)} />}
      </Block>
    );
  }

  const offline = query.error instanceof NetworkError || noConnection || provisional;
  const editable = EDITABLE.includes(order.status);
  const canUpdate = can('service_orders.update') && !offline;
  const canComplete = can('service_orders.complete') && !offline;
  const steps = nextSteps(order).filter((step) => (step.kind === 'complete' || step.kind === 'deliver' ? canComplete : canUpdate));

  const run = (step: Step) => {
    if (step.kind === 'status') action.mutate({path: 'status', body: {status: step.to}});
    else if (step.kind === 'approval') setApproving(true);
    else if (step.kind === 'complete') navigation.navigate('ServiceOrderComplete', {id});
    else navigation.navigate('ServiceOrderDeliver', {id});
  };
  const stepLabel = (step: Step) =>
    step.kind === 'status' ? step.label : step.kind === 'approval' ? t('order.approve') : step.kind === 'complete' ? t('order.complete') : t('order.deliver');

  const addPhotos = async (source: 'camera' | 'gallery') => {
    for (const photo of await pickPhotos(source)) await queue.add(id, photo.uri, photo.width, photo.height);
  };
  const confirmRemove = (attachmentId: string) =>
    Alert.alert(t('order.removePhoto'), undefined, [
      {text: t('order.back'), style: 'cancel'},
      {text: t('payment.remove'), style: 'destructive', onPress: () => remove.mutate(attachmentId)},
    ]);

  const line = (label: string, value: React.ReactNode) =>
    value ? (
      <Block flex={0} marginBottom={sizes.s}>
        <Text size={12} gray>
          {label}
        </Text>
        {typeof value === 'string' ? <Text>{value}</Text> : value}
      </Block>
    ) : null;
  const title = (text: string) => (
    <Text p semibold marginTop={sizes.sm} marginBottom={sizes.s}>
      {text}
    </Text>
  );

  return (
    <Block>
      <Block
        scroll
        padding={sizes.padding}
        contentContainerStyle={{paddingBottom: sizes.xxl}}
        refreshControl={<RefreshControl refreshing={query.isRefetching} onRefresh={() => void Promise.all([query.refetch(), attachments.refetch()])} />}>
        {offline ? <OfflineNotice error={query.error} updatedAt={query.dataUpdatedAt} /> : null}
        {provisional ? <Notice tone="warning" message={t('order.provisional')} /> : null}
        {done ? <Notice tone="success" message={t(done === 'created' ? 'order.created' : 'order.delivered', {code: order.code})} /> : null}
        {order.status === 'awaiting_approval' && order.approvalStatus === 'rejected' ? <Notice tone="warning" message={t('order.approvalRejected')} /> : null}

        <Block card flex={0} marginBottom={sizes.sm}>
          <Block row flex={0} justify="space-between" align="center" marginBottom={sizes.s}>
            <Text h5 semibold>
              {order.code}
            </Text>
            <StatusChip status={order.status} />
          </Block>
          {line(t('order.customer'), names.get(order.customerId) ?? order.contactName ?? '')}
          {order.contactPhone ? (
            <Button flex={0} shadow={false} align="flex-start" height={40} marginBottom={sizes.s} onPress={() => Linking.openURL(`tel:${order.contactPhone}`)}>
              <Text size={12} color={colors.muted}>
                {t('order.contact')}
              </Text>
              <Text primary semibold>
                {formatPhone(order.contactPhone)}
              </Text>
            </Button>
          ) : null}
          <Block row flex={0}>
            <Block>{line(t('order.priority'), PRIORITY_LABEL[order.priority])}</Block>
            <Block>{line(t('order.location'), LOCATION_LABEL[order.serviceLocation])}</Block>
          </Block>
          {line(t('order.technician'), technician ?? (order.technicianId ? '…' : t('order.none')))}
          {order.promisedAt ? (
            <Block flex={0} marginBottom={sizes.s}>
              <Text size={12} gray>
                {t('order.promised')}
              </Text>
              <Text semibold={order.overdue} color={order.overdue ? colors.danger : undefined}>
                {formatDateTime(order.promisedAt)}
                {order.overdue ? ` · ${t('orders.overdue')}` : ''}
              </Text>
            </Block>
          ) : null}
        </Block>

        {steps.length || (can('service_orders.cancel') && editable && !offline) ? (
          <Block flex={0} marginBottom={sizes.sm}>
            <Notice message={action.isError && !approving && !cancelling ? errorMessage(action.error) : null} />
            {steps.map((step, index) => (
              <Button
                key={stepLabel(step)}
                gradient={index === 0 ? gradients.primary : undefined}
                outlined={index > 0}
                primary={index > 0}
                marginBottom={sizes.s}
                disabled={action.isPending}
                onPress={() => run(step)}>
                {action.isPending && index === 0 ? (
                  <ActivityIndicator color={String(colors.white)} />
                ) : (
                  <Text white={index === 0} primary={index > 0} bold>
                    {stepLabel(step)}
                  </Text>
                )}
              </Button>
            ))}
            {can('service_orders.cancel') && editable && !offline ? (
              <Button flex={0} shadow={false} onPress={() => setCancelling(true)}>
                <Text danger semibold>
                  {t('order.cancel')}
                </Text>
              </Button>
            ) : null}
          </Block>
        ) : null}

        <Button outlined secondary marginBottom={sizes.sm} disabled={share.isPending || offline} onPress={() => share.mutate()}>
          {share.isPending ? (
            <ActivityIndicator color={String(colors.secondary)} />
          ) : (
            <Text secondary bold>
              {order.status === 'delivered' ? t('order.shareDelivery') : t('order.shareEntry')}
            </Text>
          )}
        </Button>
        <Notice message={share.isError ? errorMessage(share.error) : null} />

        {title(t('order.equipments'))}
        {order.equipments.map((e) => (
          <Block key={e.id} card flex={0} marginBottom={sizes.s}>
            <Text semibold>{[e.equipmentType, e.brand, e.model].filter(Boolean).join(' · ')}</Text>
            {e.serialNumber ? <Text size={13}>SN {e.serialNumber}</Text> : null}
            {e.imei ? <Text size={13}>IMEI {e.imei}</Text> : null}
            {e.accessories ? <Text size={13} gray>{`${t('wizard.accessories')}: ${e.accessories}`}</Text> : null}
            {e.condition ? <Text size={13} gray>{`${t('wizard.condition')}: ${e.condition}`}</Text> : null}
            {e.passwordHint ? <Text size={13} gray>{`${t('order.password')}: ${e.passwordHint}`}</Text> : null}
          </Block>
        ))}

        <Block card flex={0} marginTop={sizes.s}>
          {line(t('order.issue'), order.reportedIssue)}
          {line(t('order.diagnosis'), order.diagnosis ?? '')}
          {line(t('order.solution'), order.solution ?? '')}
        </Block>

        {order.answers?.length ? (
          <>
            {title(t('order.questionnaire'))}
            <Block card flex={0}>
              {order.answers.map((answer) => (
                <Block key={answer.id} flex={0} marginBottom={sizes.s}>
                  <Text size={12} gray>
                    {answer.question}
                  </Text>
                  <Text>{answer.answer}</Text>
                </Block>
              ))}
            </Block>
          </>
        ) : null}

        {title(t('order.items'))}
        <Block card flex={0}>
          {order.items.length === 0 ? <Text gray>{t('order.noItems')}</Text> : null}
          {order.items.map((item) => (
            <Block key={item.id} row flex={0} justify="space-between" marginBottom={sizes.xs}>
              <Block>
                <Text numberOfLines={2}>{item.description}</Text>
                <Text size={12} gray>
                  {formatQuantity(item.quantity)} × {formatMoney(item.unitPrice)}
                  {toNumber(item.discountAmount) > 0 ? ` − ${formatMoney(item.discountAmount)}` : ''}
                </Text>
                {item.lots?.length ? (
                  <Text size={12} gray>
                    {t('lots.lots')}: {lotsSummary(lotLines(item.lots), 'lot')}
                  </Text>
                ) : null}
              </Block>
              <Text semibold marginLeft={sizes.s}>
                {formatMoney(item.total)}
              </Text>
            </Block>
          ))}
          {order.items.length ? (
            <Block flex={0} marginTop={sizes.s}>
              <Block row flex={0} justify="space-between">
                <Text gray>{t('order.products')}</Text>
                <Text>{formatMoney(order.subtotalProducts)}</Text>
              </Block>
              <Block row flex={0} justify="space-between">
                <Text gray>{t('order.services')}</Text>
                <Text>{formatMoney(order.subtotalServices)}</Text>
              </Block>
              {toNumber(order.discountAmount) > 0 ? (
                <Block row flex={0} justify="space-between">
                  <Text gray>{t('order.discount')}</Text>
                  <Text>− {formatMoney(order.discountAmount)}</Text>
                </Block>
              ) : null}
              <Block row flex={0} justify="space-between">
                <Text semibold>{t('order.total')}</Text>
                <Text semibold>{formatMoney(order.total)}</Text>
              </Block>
            </Block>
          ) : null}
          {editable && canUpdate ? (
            <Button outlined primary marginTop={sizes.sm} onPress={() => navigation.navigate('ServiceOrderItems', {id})}>
              <Text primary bold>
                {t('order.editItems')}
              </Text>
            </Button>
          ) : null}
        </Block>

        {title(t('order.photos'))}
        <ScrollView horizontal showsHorizontalScrollIndicator={false}>
          {(attachments.data ?? []).map((file) => (
            <Button
              key={file.id}
              flex={0}
              marginRight={sizes.s}
              onPress={() => file.url && Linking.openURL(file.url)}
              onLongPress={() => canUpdate && confirmRemove(file.id)}
              accessibilityLabel={file.fileName}>
              {file.thumbUrl ? (
                <Image source={{uri: file.thumbUrl}} width={88} height={88} radius={sizes.s} />
              ) : (
                <Block flex={0} width={88} height={88} radius={sizes.s} color={colors.surface} align="center" justify="center" padding={sizes.xs} style={{borderWidth: 1, borderColor: colors.border}}>
                  <Text size={11} center numberOfLines={3}>
                    {file.fileName}
                  </Text>
                </Block>
              )}
            </Button>
          ))}
          {queued.map((photo) => (
            <Block key={photo.id} flex={0} marginRight={sizes.s} style={{opacity: 0.6}}>
              <Image source={{uri: photo.uri}} width={88} height={88} radius={sizes.s} />
              <Text size={10} center>
                {t('order.queued')}
              </Text>
            </Block>
          ))}
        </ScrollView>
        {!attachments.data?.length && !queued.length ? <Text gray>{t('order.noPhotos')}</Text> : null}
        {can('service_orders.update') && order.status !== 'cancelled' ? (
          <Block row flex={0} marginTop={sizes.s}>
            <Button flex={1} gradient={gradients.primary} marginRight={sizes.s} onPress={() => void addPhotos('camera')}>
              <Text white semibold>
                {t('order.addPhoto')}
              </Text>
            </Button>
            <Button flex={1} gray onPress={() => void addPhotos('gallery')}>
              <Text white semibold>
                {t('order.fromGallery')}
              </Text>
            </Button>
          </Block>
        ) : null}

        {title(t('order.history'))}
        {order.history.map((change) => (
          <Block key={change.id} row flex={0} marginBottom={sizes.xs}>
            <Block flex={0} width={110}>
              <Text size={12} gray>
                {formatDateTime(change.changedAt)}
              </Text>
            </Block>
            <Block>
              <Text size={13}>{STATUS_LABEL[change.toStatus as ServiceOrderStatus]}</Text>
              {change.notes ? (
                <Text size={12} gray>
                  {change.notes}
                </Text>
              ) : null}
            </Block>
          </Block>
        ))}
      </Block>

      <Modal visible={approving} onRequestClose={() => setApproving(false)}>
        <Text p white semibold marginBottom={sizes.sm}>
          {t('order.approval')}
        </Text>
        <Chips
          options={[
            {value: 'yes', label: t('order.approved')},
            {value: 'no', label: t('order.rejected')},
          ]}
          value={approval.approved ? 'yes' : 'no'}
          onChange={(value) => setApproval((a) => ({...a, approved: value === 'yes'}))}
        />
        <Input
          label={t('order.approvedBy')}
          value={approval.approvedByName}
          marginVertical={sizes.s}
          onChangeText={(approvedByName) => setApproval((a) => ({...a, approvedByName}))}
        />
        <Text white>{t('order.channel')}</Text>
        <Chips options={APPROVAL_CHANNELS} value={approval.channel} onChange={(channel) => setApproval((a) => ({...a, channel}))} />
        <Notice message={action.isError ? errorMessage(action.error) : null} />
        <Button
          gradient={gradients.primary}
          marginTop={sizes.sm}
          disabled={action.isPending}
          onPress={() => action.mutate({path: 'approval', body: {...approval, approvedByName: approval.approvedByName.trim() || null}})}>
          <Text white bold transform="uppercase">
            {t('order.save')}
          </Text>
        </Button>
      </Modal>

      <Modal visible={cancelling} onRequestClose={() => setCancelling(false)}>
        <Text p white semibold marginBottom={sizes.sm}>
          {t('order.cancelTitle')}
        </Text>
        <Input label={t('order.cancelReason')} value={reason} onChangeText={setReason} multiline style={{minHeight: 72, textAlignVertical: 'top'}} />
        <Notice message={action.isError ? errorMessage(action.error) : null} />
        <Button
          color={colors.danger}
          marginTop={sizes.sm}
          disabled={!reason.trim() || action.isPending}
          style={{opacity: reason.trim() ? 1 : 0.5}}
          onPress={() => action.mutate({path: 'cancel', body: {reason: reason.trim()}})}>
          <Text white bold transform="uppercase">
            {t('order.cancelConfirm')}
          </Text>
        </Button>
      </Modal>
    </Block>
  );
}
