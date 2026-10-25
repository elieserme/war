import { useEffect, useState } from "react";

import { InputAdornment, TextField, type TextFieldProps } from "@mui/material";

import { decimalText, parseDecimal } from "../../format";

type DecimalInputProps = Omit<TextFieldProps, "value" | "onChange" | "type"> & {
  value: string | number | null | undefined;
  /** Recebe o decimal como a API grava ("1234.50"), ou null quando vazio. */
  onChange: (value: string | null) => void;
  kind?: "money" | "percent" | "quantity" | "decimal" | "integer";
};

/**
 * Decimal digitado em pt-BR (vírgula decimal). Guarda o texto digitado enquanto o campo
 * tem foco e só troca pelo valor de fora quando ele muda por outro motivo (reset, cálculo).
 */
export const DecimalInput = ({ value, onChange, kind = "decimal", InputProps, onBlur, ...props }: DecimalInputProps) => {
  const [text, setText] = useState(decimalText(value));

  useEffect(() => {
    const current = parseDecimal(text);
    const external = value === null || value === undefined || value === "" ? null : String(value);
    if (external === null ? current !== null : current === null || Number(current) !== Number(external)) {
      setText(decimalText(external));
    }
    // Only an external change of the value resets the text
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [value]);

  const pattern = kind === "integer" ? /[^\d-]/g : /[^\d,.-]/g;
  return (
    <TextField
      {...props}
      value={text}
      inputMode={kind === "integer" ? "numeric" : "decimal"}
      onChange={(event) => {
        const next = event.target.value.replace(pattern, "");
        setText(next);
        onChange(parseDecimal(next));
      }}
      onBlur={(event) => {
        const parsed = parseDecimal(text);
        setText(decimalText(parsed));
        onBlur?.(event);
      }}
      InputProps={{
        ...InputProps,
        startAdornment: kind === "money" ? <InputAdornment position="start">R$</InputAdornment> : InputProps?.startAdornment,
        endAdornment: kind === "percent" ? <InputAdornment position="end">%</InputAdornment> : InputProps?.endAdornment,
      }}
    />
  );
};
