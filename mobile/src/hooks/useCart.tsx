/**
 * The cart of the sale (07 §9.7): kept on the device for each company and store, so it survives
 * closing the app. A sale is never completed offline; the cart only waits. Signing out (not an
 * expired session) forgets the carts of the device: the next user does not see them.
 */
import React, {useCallback, useContext, useEffect, useMemo, useState} from 'react';
import AsyncStorage from '@react-native-async-storage/async-storage';

import {onSession} from '../auth/session';
import {useAuth} from './useAuth';
import {useStore} from './useStore';
import {emptyCart, type Cart} from '../shared/sale';

interface CartContextValue {
  cart: Cart;
  /** Changes the cart (and keeps it) */
  update: (change: (cart: Cart) => Cart) => void;
  clear: () => void;
  count: number;
}

const CartContext = React.createContext<CartContextValue | null>(null);

const PREFIX = 'decisao.cart.';
const keyOf = (companyId: string, storeId: string) => `${PREFIX}${companyId}.${storeId}`;

async function forgetCarts() {
  const keys = await AsyncStorage.getAllKeys();
  await AsyncStorage.multiRemove(keys.filter((key) => key.startsWith(PREFIX)));
}

export function CartProvider({children}: {children: React.ReactNode}) {
  const {company} = useAuth();
  const {storeId} = useStore();
  const key = company?.id && storeId ? keyOf(company.id, storeId) : null;
  // The cart of the key it was loaded for: another company or store starts from its own
  const [state, setState] = useState<{key: string | null; cart: Cart}>({key: null, cart: emptyCart()});

  useEffect(() => {
    let alive = true;
    if (!key) return;
    AsyncStorage.getItem(key)
      .catch(() => null)
      .then((text) => {
        if (!alive) return;
        let cart = emptyCart();
        try {
          if (text) cart = {...emptyCart(), ...(JSON.parse(text) as Cart)};
        } catch {
          // a broken copy starts empty
        }
        setState({key, cart});
      });
    return () => {
      alive = false;
    };
  }, [key]);

  useEffect(
    () =>
      onSession((event) => {
        if (event.type === 'signout' && event.reason === 'signout') {
          setState({key: null, cart: emptyCart()});
          forgetCarts().catch(() => undefined);
        }
      }),
    [],
  );

  const cart = state.key === key ? state.cart : emptyCart();

  const update = useCallback(
    (change: (cart: Cart) => Cart) => {
      if (!key) return;
      setState((current) => {
        const next = change(current.key === key ? current.cart : emptyCart());
        AsyncStorage.setItem(key, JSON.stringify(next)).catch(() => undefined);
        return {key, cart: next};
      });
    },
    [key],
  );

  const clear = useCallback(() => update(() => emptyCart()), [update]);

  const value = useMemo(() => ({cart, update, clear, count: cart.lines.length}), [cart, update, clear]);
  return <CartContext.Provider value={value}>{children}</CartContext.Provider>;
}

export function useCart(): CartContextValue {
  const value = useContext(CartContext);
  if (!value) throw new Error('useCart outside CartProvider');
  return value;
}
