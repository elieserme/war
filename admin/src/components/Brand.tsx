import { Box, type SxProps, type Theme } from "@mui/material";

/**
 * The marks of decisao.net (docs/branding), in the ink of the color scheme: the dark one on
 * the light scheme, the white one on the dark scheme.
 */
const pair = (light: string, dark: string, sx: SxProps<Theme> | undefined, alt: string, srcSet?: [string, string]) => (
  <>
    <Box
      component="img"
      src={light}
      srcSet={srcSet ? `${srcSet[0]} 2x` : undefined}
      alt={alt}
      sx={[(theme) => ({ display: "block", ...theme.applyStyles("dark", { display: "none" }) }), ...(Array.isArray(sx) ? sx : [sx])]}
    />
    <Box
      component="img"
      src={dark}
      srcSet={srcSet ? `${srcSet[1]} 2x` : undefined}
      alt={alt}
      sx={[(theme) => ({ display: "none", ...theme.applyStyles("dark", { display: "block" }) }), ...(Array.isArray(sx) ? sx : [sx])]}
    />
  </>
);

/** The whole logo, "decisao.net". */
export const BrandLogo = ({ sx, alt = "decisao.net" }: { sx?: SxProps<Theme>; alt?: string }) =>
  pair("/media/brand/logo.png", "/media/brand/logo-dark.png", sx, alt, ["/media/brand/logo@2x.png", "/media/brand/logo-dark@2x.png"]);

/** The symbol of the three rings. */
export const BrandMark = ({ sx, alt = "" }: { sx?: SxProps<Theme>; alt?: string }) =>
  pair("/media/brand/mark.png", "/media/brand/mark-dark.png", sx, alt);
