/**
 * The card of a product in the stock search (07 §4: the template's horizontal Product card): the
 * thumb, the name, the SKU, the price of now and the quantity available in the store, green or red
 * like the inStock/outStock of the template's cart.
 */
import React from 'react';

import {Block, Button, Image, Text} from '..';
import {useTheme, useTranslation} from '../../hooks';
import type {Product} from '../../api/types';
import {currentPrice, formatMoney, formatQuantity} from '../../shared/format';

export default function ProductCard({
  product,
  available,
  onPress,
}: {
  product: Product;
  /** The available quantity in the store; undefined while it loads or without stock.read */
  available: number | undefined;
  onPress: () => void;
}) {
  const {t} = useTranslation();
  const {assets, colors, sizes} = useTheme();
  const {price, promo} = currentPrice(product);
  const thumb = product.imageThumbUrl ?? product.imageUrl;
  const stocked = product.kind === 'product' && product.controlsStock;

  return (
    <Block card flex={0} marginBottom={sizes.sm} padding={0}>
      <Button row flex={0} justify="flex-start" align="stretch" onPress={onPress} accessibilityRole="button" accessibilityLabel={product.name}>
        {thumb ? (
          <Image resizeMode="cover" source={{uri: thumb}} width={88} height={88} radius={sizes.cardRadius} />
        ) : (
          <Block flex={0} width={88} height={88} radius={sizes.cardRadius} align="center" justify="center" color={colors.light}>
            <Image source={assets.image} color={colors.gray} radius={0} />
          </Block>
        )}
        <Block paddingHorizontal={sizes.sm} paddingVertical={sizes.s} justify="space-between">
          <Text p semibold numberOfLines={2}>
            {product.name}
          </Text>
          <Text size={12} gray numberOfLines={1}>
            {t('product.sku')} {product.sku}
          </Text>
          <Block row flex={0} align="center" justify="space-between">
            <Text p semibold primary={promo}>
              {formatMoney(price)}
            </Text>
            {!stocked ? (
              <Text size={12} gray>
                {product.kind === 'service' ? t('product.service') : t('stock.noControl')}
              </Text>
            ) : available === undefined ? null : available > 0 ? (
              <Text size={12} semibold success>
                {t('stock.available', {qty: formatQuantity(available)})}
              </Text>
            ) : (
              <Text size={12} semibold danger>
                {t('stock.outOfStock')}
              </Text>
            )}
          </Block>
        </Block>
      </Button>
    </Block>
  );
}
