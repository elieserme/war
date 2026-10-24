import type { HttpError } from "@refinedev/core";
import { useForm } from "@refinedev/react-hook-form";

import { Edit } from "@refinedev/mui";

import type { Store } from "../../models";
import { StoreForm } from "./StoreForm";

export const StoreEdit = () => {
  const {
    saveButtonProps,
    register,
    control,
    formState: { errors },
  } = useForm<Store, HttpError, Store>({ defaultValues: { name: "", cnpj: null } });

  return (
    <Edit saveButtonProps={saveButtonProps}>
      <StoreForm register={register} control={control} errors={errors} />
    </Edit>
  );
};
