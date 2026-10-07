import { useState } from "react";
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

type LoginFormValues = {
  email: string;
  password: string;
};

export const Login = () => {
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
        setServerError(error?.message ?? "Login failed");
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
            <Typography variant="h5">Admin</Typography>
            <Typography variant="body2" color="text.secondary">
              Sign in to manage colors, brands and stores
            </Typography>
          </Box>

          {serverError && (
            <Alert severity="error" sx={{ mb: 2 }}>
              {serverError}
            </Alert>
          )}

          <Box component="form" onSubmit={onSubmit} noValidate>
            <TextField
              label="E-mail"
              type="email"
              fullWidth
              autoComplete="email"
              margin="normal"
              error={!!errors.email}
              helperText={errors.email?.message}
              InputProps={{ startAdornment: <InputAdornment position="start"><EmailOutlined /></InputAdornment> }}
              {...register("email", {
                required: "E-mail is required",
                pattern: {
                  value: /^\S+@\S+\.\S+$/,
                  message: "Enter a valid e-mail address",
                },
              })}
            />
            <TextField
              label="Password"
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
                    <IconButton size="small" onClick={() => setShowPassword((value) => !value)} edge="end">
                      {showPassword ? <VisibilityOff fontSize="small" /> : <Visibility fontSize="small" />}
                    </IconButton>
                  </InputAdornment>
                ),
              }}
              {...register("password", { required: "Password is required" })}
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
              {isLoading ? "Signing in..." : "Sign in"}
            </Button>
          </Box>

          <Box
            sx={{
              mt: 3,
              p: 1.5,
              borderRadius: 1.5,
              bgcolor: "action.hover",
              textAlign: "center",
            }}
          >
            <Typography variant="caption" color="text.secondary">
              Test user: eliesermorais@gmail.com / 12345678
            </Typography>
          </Box>
        </CardContent>
      </Card>
    </Box>
  );
};
