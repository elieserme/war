/**
 * useMutation for what must not be sent twice (a sale, a service order, a payment): while one
 * is running, another mutate is ignored, even in the same render (two quick taps).
 */
import {useCallback, useState} from 'react';
import {useMutation, type UseMutationOptions} from '@tanstack/react-query';

import {singleFlight} from '../lib/singleFlight';

export function useSubmit<TData, TVariables = void>(options: UseMutationOptions<TData, Error, TVariables>) {
  const mutation = useMutation<TData, Error, TVariables>(options);
  const [start] = useState(singleFlight);
  const {mutateAsync} = mutation;
  const mutate = useCallback(
    (variables: TVariables) => {
      start(() => mutateAsync(variables));
    },
    [start, mutateAsync],
  );
  return {...mutation, mutate};
}
