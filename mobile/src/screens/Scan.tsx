/**
 * Scan (07 §8.2): the camera in full screen with a frame, the torch and a close button. A code
 * read vibrates and looks the product up (GET /products/lookup); found, its detail opens in place
 * of the scanner; not found, the message offers the search by text or another read. Opened by the
 * cart (pick), a product found goes into the sale and the scanner reads the next one. Opened by a
 * service order (returnTo), the code read goes back to it: a serial number, or a part.
 *
 * A code that is no product may be a lot or a serial number (04 §6.3, with connection): in the
 * sale it adds its product with that lot; otherwise its path (Lot) opens.
 */
import React, {useEffect, useRef, useState} from 'react';
import {ActivityIndicator, Linking, StyleSheet, Vibration} from 'react-native';
import {CameraView, useCameraPermissions, type BarcodeScanningResult} from 'expo-camera';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Image, Text} from '../components';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import {lotsByCode} from '../api/lots';
import {lookupProduct} from '../api/stock';
import type {Product} from '../api/types';
import {useTheme, useTranslation} from '../hooks';
import {useCart} from '../hooks/useCart';
import {addProduct, addProductLot} from '../shared/sale';
import type {AppStackParams} from '../navigation/types';
import {useLocalDb} from '../sync/context';

// The codes of products: EAN, UPC, Code 128/39 (internal SKUs) and QR
const BARCODES = ['ean13', 'ean8', 'upc_a', 'upc_e', 'code128', 'code39', 'qr'] as const;

type Reading = {status: 'idle'} | {status: 'added'; name: string} | {status: 'looking'; code: string} | {status: 'notFound'; code: string} | {status: 'error'; message: string};

export default function Scan() {
  const {t} = useTranslation();
  const db = useLocalDb();
  const {assets, colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const params = useRoute<RouteProp<AppStackParams, 'Scan'>>().params;
  const pick = !!params?.pick;
  const returnTo = params?.returnTo;
  const {update} = useCart();
  const [permission, requestPermission] = useCameraPermissions();
  const [torch, setTorch] = useState(false);
  const [reading, setReading] = useState<Reading>({status: 'idle'});
  // The camera repeats a code many times a second: one read at a time
  const busy = useRef(false);
  const resetTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  useEffect(
    () => () => {
      if (resetTimer.current) clearTimeout(resetTimer.current);
    },
    [],
  );

  // Added to the sale: the next code after a moment, so the same one is not read twice
  const added = (name: string) => {
    setReading({status: 'added', name});
    if (resetTimer.current) clearTimeout(resetTimer.current);
    resetTimer.current = setTimeout(() => {
      resetTimer.current = null;
      busy.current = false;
      setReading({status: 'idle'});
    }, 1200);
  };

  const onScanned = async ({data}: BarcodeScanningResult) => {
    const code = data.trim();
    if (busy.current || !code) return;
    busy.current = true;
    Vibration.vibrate(60);
    if (returnTo) {
      // The code itself goes back (a serial number, or a part looked up by the screen)
      const back = navigation.popTo as (name: string, params: object, options: {merge: boolean}) => void;
      back(returnTo, {scanned: {code, at: Date.now()}}, {merge: true});
      return;
    }
    setReading({status: 'looking', code});
    try {
      const product = await lookupProduct(code, db);
      if (product && pick) {
        update((cart) => ({...cart, lines: addProduct(cart.lines, product)}));
        added(product.name);
        return;
      }
      if (product) {
        navigation.replace('Product', {id: product.id, name: product.name});
        return;
      }
      // A lot or serial number: the API only (the lots are not in the sync); offline, not found
      const lots = await lotsByCode(code).catch(() => []);
      if (lots.length === 1 && pick) {
        const lot = lots[0];
        const owner = await api.get<Product>(`/products/${lot.productId}`);
        update((cart) => ({...cart, lines: addProductLot(cart.lines, owner, lot.code)}));
        added(`${owner.name} · ${lot.code}`);
        return;
      }
      if (lots.length === 1) {
        navigation.replace('Lot', {id: lots[0].id, code: lots[0].code});
        return;
      }
      if (lots.length > 1 && !pick) {
        navigation.replace('Lots', {q: code});
        return;
      }
      setReading({status: 'notFound', code});
    } catch (error) {
      setReading({status: 'error', message: errorMessage(error)});
    }
  };

  const again = () => {
    busy.current = false;
    setReading({status: 'idle'});
  };

  const close = (
    <Button
      round
      color="rgba(0,0,0,0.45)"
      onPress={() => navigation.goBack()}
      accessibilityRole="button"
      accessibilityLabel={t('scan.close')}>
      <Image source={assets.close} color={colors.white} radius={0} width={14} height={14} />
    </Button>
  );

  if (!permission) return <Block color={colors.black} />;

  if (!permission.granted) {
    return (
      <Block safe color={colors.background} padding={sizes.padding} justify="center">
        <Text p center marginBottom={sizes.m}>
          {t('scan.permission')}
        </Text>
        <Button
          gradient={gradients.primary}
          marginBottom={sizes.sm}
          onPress={() => (permission.canAskAgain ? requestPermission() : Linking.openSettings())}>
          <Text white bold transform="uppercase">
            {permission.canAskAgain ? t('scan.allow') : t('scan.settings')}
          </Text>
        </Button>
        <Button onPress={() => navigation.goBack()}>
          <Text p primary semibold>
            {t('scan.close')}
          </Text>
        </Button>
      </Block>
    );
  }

  return (
    <Block color={colors.black}>
      <CameraView
        style={StyleSheet.absoluteFill}
        facing="back"
        enableTorch={torch}
        barcodeScannerSettings={{barcodeTypes: [...BARCODES]}}
        onBarcodeScanned={reading.status === 'idle' ? onScanned : undefined}
      />
      <Block safe justify="space-between" padding={sizes.padding}>
        <Block row flex={0} justify="space-between" align="center">
          {close}
          <Button
            flex={0}
            rounded
            paddingHorizontal={sizes.sm}
            color={torch ? colors.white : 'rgba(0,0,0,0.45)'}
            onPress={() => setTorch((on) => !on)}
            accessibilityRole="switch"
            accessibilityState={{checked: torch}}>
            <Text semibold color={torch ? colors.black : colors.white}>
              {t('scan.torch')}
            </Text>
          </Button>
        </Block>

        <Block flex={0} align="center">
          <Block flex={0} width={sizes.width * 0.75} height={sizes.width * 0.45} radius={sizes.cardRadius} style={styles.frame} />
          <Text white center marginTop={sizes.sm}>
            {t('scan.title')}
          </Text>
        </Block>

        <Block flex={0} style={{minHeight: sizes.xxl * 2}}>
          {reading.status === 'added' ? (
            <Block card flex={0} padding={sizes.sm}>
              <Notice tone="success" message={t('cart.added', {name: reading.name})} />
              <Button gradient={gradients.primary} onPress={() => navigation.goBack()}>
                <Text white semibold>
                  {t('navigation.cart')}
                </Text>
              </Button>
            </Block>
          ) : reading.status === 'looking' ? (
            <Block card flex={0} row align="center" padding={sizes.sm}>
              <ActivityIndicator color={String(colors.primary)} />
              <Text marginLeft={sizes.s}>{t('scan.looking', {code: reading.code})}</Text>
            </Block>
          ) : reading.status === 'notFound' || reading.status === 'error' ? (
            <Block card flex={0} padding={sizes.sm}>
              {reading.status === 'notFound' ? (
                <Notice tone="warning" message={t('scan.notFound', {code: reading.code})} />
              ) : (
                <Notice message={reading.message} />
              )}
              <Block row flex={0} justify="space-between">
                {reading.status === 'notFound' ? (
                  <Button flex={1} gray marginRight={sizes.s} onPress={() => (pick ? navigation.replace('Stock', {q: reading.code, pick}) : navigation.popTo('Stock', {q: reading.code}))}>
                    <Text white semibold>
                      {t('scan.searchText')}
                    </Text>
                  </Button>
                ) : null}
                <Button flex={1} gradient={gradients.primary} onPress={again}>
                  <Text white semibold>
                    {t('scan.again')}
                  </Text>
                </Button>
              </Block>
            </Block>
          ) : null}
        </Block>
      </Block>
    </Block>
  );
}

const styles = StyleSheet.create({
  frame: {borderWidth: 3, borderColor: 'rgba(255,255,255,0.9)', backgroundColor: 'transparent'},
});
