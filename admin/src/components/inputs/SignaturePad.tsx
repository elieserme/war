import { useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";

import { Box, Button, Stack, Typography } from "@mui/material";

type SignaturePadProps = {
  label: string;
  /** PNG em data URL, ou null sem assinatura. */
  onChange: (value: string | null) => void;
};

/** Assinatura desenhada com o mouse ou o dedo, entregue como PNG em base64 (04 §9). */
export const SignaturePad = ({ label, onChange }: SignaturePadProps) => {
  const { t } = useTranslation();
  const canvas = useRef<HTMLCanvasElement>(null);
  const drawing = useRef(false);
  const drawn = useRef(false);

  useEffect(() => {
    const context = canvas.current?.getContext("2d");
    if (context) {
      context.lineWidth = 2;
      context.lineCap = "round";
      context.strokeStyle = "#111827";
    }
  }, []);

  const point = (event: React.PointerEvent<HTMLCanvasElement>) => {
    const rect = event.currentTarget.getBoundingClientRect();
    const scale = event.currentTarget.width / rect.width;
    return { x: (event.clientX - rect.left) * scale, y: (event.clientY - rect.top) * scale };
  };

  const clear = () => {
    const element = canvas.current;
    element?.getContext("2d")?.clearRect(0, 0, element.width, element.height);
    drawn.current = false;
    onChange(null);
  };

  return (
    <Box>
      <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 0.5 }}>
        <Typography variant="subtitle2">{label}</Typography>
        <Button size="small" onClick={clear}>
          {t("inputs.clearSignature")}
        </Button>
      </Stack>
      <Box
        component="canvas"
        ref={canvas}
        width={600}
        height={180}
        sx={{ width: "100%", height: 150, border: 1, borderColor: "divider", borderRadius: 1, touchAction: "none", bgcolor: "#fff" }}
        onPointerDown={(event: React.PointerEvent<HTMLCanvasElement>) => {
          const context = event.currentTarget.getContext("2d");
          const { x, y } = point(event);
          context?.beginPath();
          context?.moveTo(x, y);
          drawing.current = true;
          event.currentTarget.setPointerCapture(event.pointerId);
        }}
        onPointerMove={(event: React.PointerEvent<HTMLCanvasElement>) => {
          if (!drawing.current) return;
          const context = event.currentTarget.getContext("2d");
          const { x, y } = point(event);
          context?.lineTo(x, y);
          context?.stroke();
          drawn.current = true;
        }}
        onPointerUp={(event: React.PointerEvent<HTMLCanvasElement>) => {
          drawing.current = false;
          if (drawn.current) onChange(event.currentTarget.toDataURL("image/png"));
        }}
      />
      <Typography variant="caption" color="text.secondary">
        {t("inputs.signatureHelp")}
      </Typography>
    </Box>
  );
};
