import type { HttpError } from "@refinedev/core";
import { useForm } from "@refinedev/react-hook-form";

import { Create } from "@refinedev/mui";

import type { Store } from "../../models";
import { StoreForm } from "./StoreForm";

export const StoreCreate = () => {
  const {
    saveButtonProps,
    register,
    control,
    formState: { errors },
  } = useForm<Store, HttpError, Store>({ defaultValues: { name: "", cnpj: null } });

  return (
    <Create saveButtonProps={saveButtonProps}>
      <StoreForm register={register} control={control} errors={errors} />
    </Create>
  );
};
