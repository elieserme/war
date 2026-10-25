import { forwardRef } from "react";
import { IMaskInput } from "react-imask";

import { TextField, type TextFieldProps } from "@mui/material";

/**
 * Máscaras dos documentos, do telefone e do CEP (01 §5.3). O campo guarda o valor sem
 * pontuação (o CNPJ em maiúsculas), como a API grava, e mostra o valor formatado.
 */
const MASKS = {
  // 12 caracteres [0-9A-Z] e 2 dígitos verificadores (CNPJ alfanumérico, 01 §5.3)
  cnpj: {
    mask: "**.***.***/****-00",
    definitions: { "*": /[0-9A-Za-z]/ },
    prepareChar: (char: string) => char.toUpperCase(),
  },
  cpf: { mask: "000.000.000-00" },
  // Fixo (10 dígitos) ou celular (11 dígitos), com DDD
  phone: { mask: [{ mask: "(00) 0000-0000" }, { mask: "(00) 00000-0000" }] },
  cep: { mask: "00000-000" },
} as const;

export type MaskKind = keyof typeof MASKS;

type MaskInputProps = {
  kind: MaskKind;
  name: string;
  onChange: (event: { target: { name: string; value: string } }) => void;
};

// IMaskInput as the input element of the MUI TextField
const MaskInput = forwardRef<HTMLInputElement, MaskInputProps>(({ kind, onChange, ...props }, ref) => (
  <IMaskInput
    {...props}
    {...(MASKS[kind] as object)}
    inputRef={ref}
    unmask
    onAccept={(value: string) => onChange({ target: { name: props.name, value } })}
  />
));
MaskInput.displayName = "MaskInput";

type MaskedTextFieldProps = Omit<TextFieldProps, "value" | "onChange"> & {
  kind: MaskKind;
  value: string | null | undefined;
  /** Recebe o valor sem a máscara. */
  onChange: (value: string) => void;
};

export const MaskedTextField = ({ kind, value, onChange, InputProps, inputProps, ...props }: MaskedTextFieldProps) => (
  <TextField
    {...props}
    value={value ?? ""}
    onChange={(event) => onChange(event.target.value)}
    InputProps={{ ...InputProps, inputComponent: MaskInput as never }}
    inputProps={{ ...inputProps, kind, inputMode: kind === "cnpj" ? "text" : "numeric" }}
  />
);
