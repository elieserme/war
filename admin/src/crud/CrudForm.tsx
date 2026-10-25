import { useEffect } from "react";
import type { HttpError } from "@refinedev/core";
import { useForm } from "@refinedev/react-hook-form";
import { useTranslation } from "react-i18next";
import type { FieldValues } from "react-hook-form";

import { Box } from "@mui/material";
import { Create, Edit } from "@refinedev/mui";

import { FormFields } from "./FormFields";
import type { ResourceDef, Values } from "./types";

// Every field of the form starts with a value: refine only fills the fields it knows
function emptyValues(def: ResourceDef): Values {
  return Object.fromEntries(
    def.fields
      .filter((field) => !field.readOnly)
      .map((field) => [field.name, field.type === "array" || field.type === "tags" ? [] : field.type === "boolean" ? false : null]),
  );
}

/** Create and edit of a resource with the fields of its definition. */
export const CrudForm = ({ def, action }: { def: ResourceDef; action: "create" | "edit" }) => {
  const { t } = useTranslation();
  const {
    saveButtonProps,
    control,
    reset,
    refineCore: { query, onFinish },
    handleSubmit,
    getValues,
    setValue,
    formState: { errors },
  } = useForm<FieldValues, HttpError, FieldValues>({
    refineCoreProps: { resource: def.name, action, redirect: "show" },
    defaultValues: { ...emptyValues(def), ...(action === "create" ? def.defaults?.() : {}) },
  });

  const record = query?.data?.data as Values | undefined;

  // Nested collections and fields without a default are loaded explicitly
  useEffect(() => {
    if (action === "edit" && record) {
      reset({ ...emptyValues(def), ...record });
    }
  }, [action, def, record, reset]);

  // Collections only shown (the payments of a sale) are not sent back
  const shownOnly = def.fields.filter((field) => field.readOnly && field.type === "array").map((field) => field.name);
  const save = {
    ...saveButtonProps,
    onClick: handleSubmit((values) => {
      const payload = Object.fromEntries(Object.entries(values).filter(([name]) => !shownOnly.includes(name)));
      // refine already shows the error, and the 422 messages go to the inputs
      return onFinish(def.toApi ? def.toApi(payload) : payload).catch(() => undefined);
    }),
  };

  const content = (
    <Box sx={{ maxWidth: 1000 }}>
      {def.formTools?.({ getValues, setValue: (name, value) => setValue(name, value, { shouldDirty: true }) })}
      <FormFields fields={def.fields} control={control} errors={errors} scope={`${def.key}.fields`} editing={action === "edit"} />
    </Box>
  );

  return action === "create" ? (
    <Create resource={def.name} title={t(`${def.key}.titles.create`)} saveButtonProps={save}>
      {content}
    </Create>
  ) : (
    <>
      <Edit resource={def.name} title={t(`${def.key}.titles.edit`)} saveButtonProps={save} canDelete={false}>
        {content}
      </Edit>
      {record && def.editExtra?.(record, () => query?.refetch())}
    </>
  );
};
