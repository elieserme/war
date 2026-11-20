/**
 * The preferences of the device (07 §2.2): dark mode and the theme. The data of the API live in
 * TanStack Query, the session in useAuth and the store in useStore.
 */
import React, {useCallback, useContext, useEffect, useState} from 'react';
import {useColorScheme} from 'react-native';
import Storage from '@react-native-async-storage/async-storage';

import {IUseData} from '../constants/types';
import {light, dark} from '../constants';

export const DataContext = React.createContext({});

export const DataProvider = ({children}: {children: React.ReactNode}) => {
  // Until the user picks one, the mode of the phone
  const system = useColorScheme() === 'dark';
  const [chosen, setChosen] = useState<boolean | null>(null);
  const isDark = chosen ?? system;
  const theme = isDark ? dark : light;

  useEffect(() => {
    Storage.getItem('isDark')
      .then((value) => value !== null && setChosen(JSON.parse(value)))
      .catch(() => {});
  }, []);

  const handleIsDark = useCallback((payload: boolean) => {
    setChosen(payload);
    Storage.setItem('isDark', JSON.stringify(payload)).catch(() => {});
  }, []);

  const contextValue = {isDark, handleIsDark, theme};

  return <DataContext.Provider value={contextValue}>{children}</DataContext.Provider>;
};

export const useData = () => useContext(DataContext) as IUseData;
