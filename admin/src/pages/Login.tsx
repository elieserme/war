import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useLogin } from "@refinedev/core";

import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  IconButton,
  InputAdornment,
  TextField,
  Typography,
} from "@mui/material";
import { EmailOutlined, LockOutlined, Login as LoginIcon, Visibility, VisibilityOff } from "@mui/icons-material";
import { useForm } from "react-hook-form";
import { ThemeModeButton } from "../components/ThemeModeButton";

type LoginFormValues = {
  email: string;
  password: string;
};

export const Login = () => {
  const { t } = useTranslation();
  const { mutate: login, isLoading } = useLogin<LoginFormValues>();
  const [showPassword, setShowPassword] = useState(false);
  const [serverError, setServerError] = useState<string | null>(null);

  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<LoginFormValues>({
    defaultValues: { email: "", password: "" },
  });

  const onSubmit = handleSubmit((values) => {
    setServerError(null);
    login(values, {
      onError: (error) => {
        setServerError(error?.message ?? t("auth.invalidCredentials"));
      },
    });
  });

  return (
    <Box
      sx={{
        minHeight: "100vh",
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
        bgcolor: "background.default",
        p: 2,
      }}
    >
      <Box sx={{ position: "fixed", top: 16, right: 16 }}>
        <ThemeModeButton />
      </Box>
      <Card sx={{ width: "100%", maxWidth: 420 }}>
        <CardContent sx={{ p: 4 }}>
          <Box sx={{ display: "flex", flexDirection: "column", alignItems: "center", mb: 3 }}>
            <Box
              sx={{
                width: 48,
                height: 48,
                borderRadius: 2,
                bgcolor: "primary.main",
                color: "primary.contrastText",
                display: "flex",
                alignItems: "center",
                justifyContent: "center",
                mb: 1.5,
              }}
            >
              <LoginIcon />
            </Box>
            <Typography variant="h5">{t("pages.login.signin")}</Typography>
            <Typography variant="body2" color="text.secondary">
              {t("pages.login.title")}
            </Typography>
          </Box>

          {serverError && (
            <Alert severity="error" sx={{ mb: 2 }}>
              {serverError}
            </Alert>
          )}

          <Box component="form" onSubmit={onSubmit} noValidate>
            <TextField
              label={t("pages.login.fields.email")}
              type="email"
              fullWidth
              autoComplete="email"
              margin="normal"
              error={!!errors.email}
              helperText={errors.email?.message}
              InputProps={{ startAdornment: <InputAdornment position="start"><EmailOutlined /></InputAdornment> }}
              {...register("email", {
                required: t("pages.login.errors.requiredEmail"),
                pattern: {
                  value: /^\S+@\S+\.\S+$/,
                  message: t("pages.login.errors.validEmail"),
                },
              })}
            />
            <TextField
              label={t("pages.login.fields.password")}
              type={showPassword ? "text" : "password"}
              fullWidth
              autoComplete="current-password"
              margin="normal"
              error={!!errors.password}
              helperText={errors.password?.message}
              InputProps={{
                startAdornment: <InputAdornment position="start"><LockOutlined /></InputAdornment>,
                endAdornment: (
                  <InputAdornment position="end">
                    <IconButton
                      size="small"
                      aria-label={showPassword ? t("pages.login.hidePassword") : t("pages.login.showPassword")}
                      onClick={() => setShowPassword((value) => !value)}
                      edge="end"
                    >
                      {showPassword ? <VisibilityOff fontSize="small" /> : <Visibility fontSize="small" />}
                    </IconButton>
                  </InputAdornment>
                ),
              }}
              {...register("password", { required: t("pages.login.errors.requiredPassword") })}
            />
            <Button
              type="submit"
              fullWidth
              variant="contained"
              size="large"
              disabled={isLoading}
              sx={{ mt: 2.5 }}
              startIcon={<LoginIcon />}
            >
              {isLoading ? t("pages.login.signingIn") : t("pages.login.signin")}
            </Button>
          </Box>

        </CardContent>
      </Card>
    </Box>
  );
};
