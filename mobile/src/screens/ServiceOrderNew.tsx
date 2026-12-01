/**
 * Nova OS (07 §10.2), a wizard of five steps: the customer (picked or registered on the spot), the
 * equipments (the serial number typed or read by the camera), the defect and the photos, the
 * service (technician, priority, promised date, where) and the review. Abrir OS sends POST
 * /service-orders; the photos go into the queue of the device and up from there (07 §10.5), so the
 * order opens even when the photos cannot go up now. Then the order opens with the receipt of entry.
 * Without connection, who has service_orders.offline opens it on the device (13 §4.3): kept with a
 * provisional code and sent by the sync, before its photos.
 */
import React, {useState} from 'react';
import {ActivityIndicator, ScrollView} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQueryClient} from '@tanstack/react-query';

import {Block, Button, Image, Input, Text} from '../components';
import Chips from '../components/erp/Chips';
import Notice from '../components/erp/Notice';
import {api, errorMessage, NetworkError} from '../api/client';
import {useMembers} from '../api/serviceOrders';
import type {ServiceOrder} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {usePhotoQueue} from '../hooks/usePhotoQueue';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import {resendId} from '../lib/resendId';
import {pickPhotos} from '../lib/pickPhotos';
import type {AppStackParams} from '../navigation/types';
import {formatDate, formatPhone, parseDateText} from '../shared/format';
import {
  emptyEquipment,
  emptyNewOrder,
  LOCATION_LABEL,
  LOCATIONS,
  newOrderBody,
  PRIORITIES,
  PRIORITY_LABEL,
  type EquipmentDraft,
  type NewOrder,
} from '../shared/serviceOrder';
import {useOfflineWriter} from '../hooks/useSync';
import {useOffline} from '../sync/context';
import {recordServiceOrder, type OrderBody} from '../sync/serviceOrder';

const LAST = 4;

export default function ServiceOrderNew() {
  const {t} = useTranslation();
  const {user, can} = useAuth();
  const {storeId} = useStore();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const route = useRoute<RouteProp<AppStackParams, 'ServiceOrderNew'>>();
  const queryClient = useQueryClient();
  const queue = usePhotoQueue();
  const writer = useOfflineWriter('service_orders.offline');
  const noConnection = useOffline();
  const members = useMembers();

  const [step, setStep] = useState(0);
  const [order, setOrder] = useState<NewOrder>(emptyNewOrder);
  const [promisedText, setPromisedText] = useState('');
  const [tried, setTried] = useState(false);
  // The equipment whose serial number the scanner reads
  const [scanning, setScanning] = useState(0);

  // The customer picked and the code read come back as params ("state from props")
  const [shown, setShown] = useState(route.params);
  if (shown !== route.params) {
    setShown(route.params);
    const {customer, scanned} = route.params ?? {};
    if (customer && customer.id !== shown?.customer?.id) setOrder((o) => ({...o, customer}));
    if (scanned && scanned.at !== shown?.scanned?.at) {
      setOrder((o) => ({...o, equipments: o.equipments.map((e, i) => (i === scanning ? {...e, serialNumber: scanned.code} : e))}));
    }
  }

  const patchEquipment = (key: string, value: Partial<EquipmentDraft>) =>
    setOrder((o) => ({...o, equipments: o.equipments.map((e) => (e.key === key ? {...e, ...value} : e))}));

  const promisedDay = promisedText.trim() ? parseDateText(promisedText) : null;
  const problems = [
    !order.customer && t('wizard.customerRequired'),
    !order.equipments.some((e) => e.equipmentType.trim()) && t('wizard.equipmentRequired'),
    !order.reportedIssue.trim() && t('wizard.issueRequired'),
    promisedText.trim() && !promisedDay && t('wizard.invalidDate'),
  ];
  // The steps of each problem above
  const stepOf = [0, 1, 2, 3];
  const problem = problems[step];

  const [orderId] = useState(resendId);
  const create = useSubmit({
    mutationFn: async () => {
      const body = newOrderBody(order, storeId as string, promisedDay);
      // The id of the app: sent again (the answer lost), the same order
      const id = orderId.of(body);
      if (!noConnection || !writer) {
        try {
          return await api.post<ServiceOrder>('/service-orders', {...body, id});
        } catch (error) {
          if (!(error instanceof NetworkError) || !writer) throw error;
        }
      }
      if (!writer) throw new NetworkError();
      const kept = await recordServiceOrder(writer.db, writer.engine, {
        id,
        body: body as unknown as OrderBody,
        userId: writer.userId,
        deviceNumber: writer.deviceNumber,
        now: new Date(),
      });
      writer.wake();
      return kept;
    },
    onSuccess: async (created) => {
      orderId.clear();
      queryClient.invalidateQueries({queryKey: ['service-orders']});
      for (const photo of order.photos) {
        await queue.add(created.id, photo.uri, photo.width, photo.height).catch(() => undefined);
      }
      navigation.replace('ServiceOrder', {id: created.id, code: created.code, done: 'created'});
    },
  });

  const next = () => {
    setTried(true);
    if (problem) return;
    setTried(false);
    if (step < LAST) setStep(step + 1);
    else {
      const first = problems.findIndex(Boolean);
      if (first >= 0) setStep(stepOf[first]);
      else create.mutate();
    }
  };

  const addPhotos = async (source: 'camera' | 'gallery') => {
    const photos = await pickPhotos(source);
    if (photos.length) setOrder((o) => ({...o, photos: [...o.photos, ...photos]}));
  };

  const technicians = [
    {value: '', label: t('wizard.noTechnician')},
    ...(user ? [{value: user.id, label: t('wizard.me')}] : []),
    ...(members.data ?? []).filter((m) => m.user.id !== user?.id).map((m) => ({value: m.user.id, label: m.user.name})),
  ];

  const field = (label: string, value: string, onChange: (text: string) => void, extra: Partial<React.ComponentProps<typeof Input>> = {}) => (
    <Input label={label} value={value} onChangeText={onChange} marginBottom={sizes.s} {...extra} />
  );

  const steps: React.ReactNode[] = [
    // 1. The customer
    <Block key="customer" flex={0}>
      {order.customer ? (
        <Block card flex={0} marginBottom={sizes.sm}>
          <Text size={12} gray>
            {t('order.customer')}
          </Text>
          <Text p semibold>
            {order.customer.name}
          </Text>
        </Block>
      ) : null}
      <Button outlined primary marginBottom={sizes.sm} onPress={() => navigation.navigate('CustomerPicker', {returnTo: 'ServiceOrderNew'})}>
        <Text primary bold>
          {t('wizard.chooseCustomer')}
        </Text>
      </Button>
      {field(t('order.contact'), order.contactPhone, (contactPhone) => setOrder((o) => ({...o, contactPhone})), {keyboardType: 'phone-pad'})}
    </Block>,
    // 2. The equipments
    <Block key="equipments" flex={0}>
      {order.equipments.map((equipment, index) => (
        <Block key={equipment.key} card flex={0} marginBottom={sizes.sm}>
          <Block row flex={0} justify="space-between" align="center">
            <Text p semibold>
              {t('order.equipment')} {order.equipments.length > 1 ? index + 1 : ''}
            </Text>
            {order.equipments.length > 1 ? (
              <Button flex={0} onPress={() => setOrder((o) => ({...o, equipments: o.equipments.filter((e) => e.key !== equipment.key)}))}>
                <Text danger semibold>
                  {t('wizard.removeEquipment')}
                </Text>
              </Button>
            ) : null}
          </Block>
          {field(t('wizard.equipmentType'), equipment.equipmentType, (equipmentType) => patchEquipment(equipment.key, {equipmentType}), {
            danger: tried && index === 0 && !equipment.equipmentType.trim(),
          })}
          {field(t('wizard.brand'), equipment.brand, (brand) => patchEquipment(equipment.key, {brand}))}
          {field(t('wizard.model'), equipment.model, (model) => patchEquipment(equipment.key, {model}))}
          <Block row flex={0} align="flex-end">
            <Block>{field(t('wizard.serial'), equipment.serialNumber, (serialNumber) => patchEquipment(equipment.key, {serialNumber}), {autoCapitalize: 'characters'})}</Block>
            <Button
              gradient={gradients.secondary}
              marginLeft={sizes.s}
              marginBottom={sizes.s}
              height={sizes.inputHeight}
              paddingHorizontal={sizes.sm}
              onPress={() => {
                setScanning(index);
                navigation.navigate('Scan', {returnTo: 'ServiceOrderNew'});
              }}>
              <Text white semibold>
                {t('wizard.scanSerial')}
              </Text>
            </Button>
          </Block>
          {field(t('wizard.imei'), equipment.imei, (imei) => patchEquipment(equipment.key, {imei}), {keyboardType: 'number-pad'})}
          {field(t('wizard.accessories'), equipment.accessories, (accessories) => patchEquipment(equipment.key, {accessories}))}
          {field(t('wizard.condition'), equipment.condition, (condition) => patchEquipment(equipment.key, {condition}))}
          {field(t('wizard.password'), equipment.passwordHint, (passwordHint) => patchEquipment(equipment.key, {passwordHint}), {secureTextEntry: true, autoCapitalize: 'none'})}
        </Block>
      ))}
      <Button outlined primary onPress={() => setOrder((o) => ({...o, equipments: [...o.equipments, emptyEquipment()]}))}>
        <Text primary bold>
          {t('wizard.addEquipment')}
        </Text>
      </Button>
    </Block>,
    // 3. The defect and the photos
    <Block key="issue" flex={0}>
      {field(t('wizard.issue'), order.reportedIssue, (reportedIssue) => setOrder((o) => ({...o, reportedIssue})), {
        multiline: true,
        numberOfLines: 4,
        style: {minHeight: 96, textAlignVertical: 'top'},
        danger: tried && !order.reportedIssue.trim(),
      })}
      <Text p semibold marginTop={sizes.s} marginBottom={sizes.s}>
        {t('order.photos')}
      </Text>
      <ScrollView horizontal showsHorizontalScrollIndicator={false}>
        {order.photos.map((photo) => (
          <Button
            key={photo.uri}
            flex={0}
            marginRight={sizes.s}
            onLongPress={() => setOrder((o) => ({...o, photos: o.photos.filter((p) => p.uri !== photo.uri)}))}
            accessibilityHint={t('order.removePhoto')}>
            <Image source={{uri: photo.uri}} width={88} height={88} radius={sizes.s} />
          </Button>
        ))}
      </ScrollView>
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
      <Text size={12} gray marginTop={sizes.s}>
        {t('wizard.photosLater')}
      </Text>
    </Block>,
    // 4. The service
    <Block key="service" flex={0}>
      {can('users.read') || user ? (
        <>
          <Text semibold>{t('order.technician')}</Text>
          <Chips options={technicians} value={order.technicianId ?? ''} onChange={(id) => setOrder((o) => ({...o, technicianId: id || null}))} />
        </>
      ) : null}
      <Text semibold marginTop={sizes.s}>
        {t('order.priority')}
      </Text>
      <Chips options={PRIORITIES.map((p) => ({value: p, label: PRIORITY_LABEL[p]}))} value={order.priority} onChange={(priority) => setOrder((o) => ({...o, priority}))} />
      <Text semibold marginTop={sizes.s}>
        {t('order.location')}
      </Text>
      <Chips
        options={LOCATIONS.map((l) => ({value: l, label: LOCATION_LABEL[l]}))}
        value={order.serviceLocation}
        onChange={(serviceLocation) => setOrder((o) => ({...o, serviceLocation}))}
      />
      <Block flex={0} marginTop={sizes.s}>
        {field(t('order.promised'), promisedText, setPromisedText, {
          placeholder: t('wizard.promisedHint'),
          keyboardType: 'numbers-and-punctuation',
          danger: !!promisedText.trim() && !promisedDay,
        })}
      </Block>
    </Block>,
    // 5. The review
    <Block key="review" card flex={0}>
      {[
        [t('order.customer'), order.customer?.name ?? '—'],
        [t('order.contact'), order.contactPhone ? formatPhone(order.contactPhone) : '—'],
        [
          t('order.equipments'),
          order.equipments
            .filter((e) => e.equipmentType.trim())
            .map((e) => [e.equipmentType, e.brand, e.model].filter(Boolean).join(' ') + (e.serialNumber ? ` · SN ${e.serialNumber}` : ''))
            .join('\n') || '—',
        ],
        [t('order.issue'), order.reportedIssue.trim() || '—'],
        [t('order.photos'), String(order.photos.length)],
        [t('order.technician'), technicians.find((x) => x.value === (order.technicianId ?? ''))?.label ?? '—'],
        [t('order.priority'), PRIORITY_LABEL[order.priority]],
        [t('order.location'), LOCATION_LABEL[order.serviceLocation]],
        [t('order.promised'), promisedDay ? formatDate(promisedDay) : '—'],
      ].map(([label, value]) => (
        <Block key={label} flex={0} marginBottom={sizes.s}>
          <Text size={12} gray>
            {label}
          </Text>
          <Text>{value}</Text>
        </Block>
      ))}
    </Block>,
  ];

  const titles = t('wizard.steps', {returnObjects: true}) as unknown as string[];

  return (
    <Block>
      <Block flex={0} color={colors.card} paddingHorizontal={sizes.padding} paddingVertical={sizes.s}>
        <Text size={12} gray>
          {step + 1}/{LAST + 1}
        </Text>
        <Text h5 semibold>
          {titles[step]}
        </Text>
        <Block row flex={0} marginTop={sizes.xs}>
          {steps.map((_, index) => (
            <Block key={index} height={4} radius={2} marginRight={index < LAST ? 4 : 0} color={index <= step ? colors.primary : colors.light} />
          ))}
        </Block>
      </Block>
      <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled" contentContainerStyle={{paddingBottom: sizes.xxl}}>
        {steps[step]}
      </Block>
      <Block flex={0} color={colors.card} padding={sizes.padding}>
        {noConnection && writer ? <Notice tone="warning" message={t('wizard.offline')} /> : null}
        <Notice message={create.isError ? errorMessage(create.error) : tried && problem ? problem : null} />
        <Block row flex={0}>
          {step > 0 ? (
            <Button flex={1} gray marginRight={sizes.s} onPress={() => setStep(step - 1)}>
              <Text white semibold>
                {t('wizard.back')}
              </Text>
            </Button>
          ) : null}
          <Button flex={2} gradient={gradients.primary} disabled={create.isPending || !storeId} onPress={next}>
            {create.isPending ? (
              <ActivityIndicator color={String(colors.white)} />
            ) : (
              <Text white bold transform="uppercase">
                {step < LAST ? t('wizard.next') : t('wizard.create')}
              </Text>
            )}
          </Button>
        </Block>
      </Block>
    </Block>
  );
}
