import { useEffect, useState, type FormEvent } from "react";
import QRCode from "qrcode";

import { EmailOutlined, LockOutlined, Login as LoginIcon, PhonelinkLockOutlined } from "@mui/icons-material";
import { Alert, Box, Button, Card, CardContent, InputAdornment, Link, TextField, Typography } from "@mui/material";

import { api, nextPlatform, type AuthResponse, type Challenge } from "../api";
import { useAuth } from "../auth";
import { BrandLogo } from "../components/Brand";
import { errorMessage } from "../components/common";
import { ThemeModeButton } from "../components/ThemeModeButton";

/**
 * The signin of the platform, in two steps: e-mail and password, then the code of the
 * authenticator app. The first time, the account has no app yet: the QR code (and the secret,
 * to type) is shown, and the code confirms the app holds it.
 */
export const Login = () => {
  const { signedIn } = useAuth();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [challenge, setChallenge] = useState<Challenge | null>(null);
  const [recover, setRecover] = useState(false);
  const [enrolled, setEnrolled] = useState<AuthResponse | null>(null);
  const recovering = nextPlatform && (recover || challenge?.step === "recovery");
  const [qr, setQr] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setQr(null);
    if (challenge?.otpauthUrl) {
      void QRCode.toDataURL(challenge.otpauthUrl, { margin: 1, width: 200 }).then(setQr);
    }
  }, [challenge]);

  const run = async (event: FormEvent, fn: () => Promise<void>) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await fn();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  const signin = (event: FormEvent) =>
    run(event, async () => {
      setChallenge(await api.post<Challenge>("/auth/signin", { email, password }));
      setPassword("");
      setRecover(false);
      setCode("");
    });

  const verify = (event: FormEvent) =>
    run(event, async () => {
      const input = { challenge: challenge?.challenge, code };
      if (recovering) {
        setChallenge(await api.post<Challenge>("/auth/recover", input));
        setRecover(false);
        setCode("");
        return;
      }
      const auth = await api.post<AuthResponse>("/auth/verify", input);
      setChallenge(null);
      setCode("");
      if (nextPlatform && auth.recoveryCodes?.length) setEnrolled(auth);
      else signedIn(auth);
    });

  return (
    <Box sx={{ minHeight: "100vh", display: "flex", alignItems: "center", justifyContent: "center", bgcolor: "background.default", p: 2 }}>
      <Box sx={{ position: "fixed", top: 16, right: 16 }}>
        <ThemeModeButton />
      </Box>
      <Card sx={{ width: "100%", maxWidth: 420 }}>
        <CardContent sx={{ p: 4 }}>
          <Box sx={{ display: "flex", flexDirection: "column", alignItems: "center", mb: 3 }}>
            <BrandLogo sx={{ height: 56, width: "auto", mb: 2 }} />
            <Typography variant="h5">Plataforma</Typography>
            <Typography variant="body2" color="text.secondary">
              Acesso dos operadores do decisao.net
            </Typography>
          </Box>

          {error && (
            <Alert severity="error" sx={{ mb: 2 }}>
              {error}
            </Alert>
          )}

          {enrolled ? (
            <Box>
              <Typography variant="h6">Códigos de recuperação</Typography>
              <Typography variant="body2">Guarde os códigos em local seguro. Cada um funciona uma vez e esta tela não será exibida novamente para este conjunto.</Typography>
              <Box component="pre" sx={{ my: 2, fontSize: 16, userSelect: "all" }}>{enrolled.recoveryCodes?.join("\n")}</Box>
              <Button fullWidth variant="contained" onClick={() => signedIn(enrolled)}>Guardei os códigos</Button>
            </Box>
          ) : !challenge ? (
            <Box component="form" onSubmit={signin}>
              <TextField
                label="E-mail"
                type="email"
                fullWidth
                required
                autoComplete="username"
                margin="normal"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                slotProps={{ input: { startAdornment: <InputAdornment position="start"><EmailOutlined /></InputAdornment> } }}
              />
              <TextField
                label="Senha"
                type="password"
                fullWidth
                required
                autoComplete="current-password"
                margin="normal"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                slotProps={{ input: { startAdornment: <InputAdornment position="start"><LockOutlined /></InputAdornment> } }}
              />
              <Button type="submit" fullWidth variant="contained" size="large" disabled={busy} sx={{ mt: 2.5 }} startIcon={<LoginIcon />}>
                {busy ? "Entrando…" : "Continuar"}
              </Button>
            </Box>
          ) : (
            <Box component="form" onSubmit={verify}>
              {recovering ? (
                <Typography variant="body2">Use um código descartável para encerrar as sessões anteriores e configurar outro autenticador. Se não tiver códigos, solicite a redefinição a outro administrador.</Typography>
              ) : challenge.step === "setup" ? (
                <>
                  <Typography variant="subtitle2" gutterBottom>
                    Configure o segundo fator
                  </Typography>
                  <Typography variant="body2" color="text.secondary">
                    Leia o QR code no app autenticador (Google Authenticator, Microsoft Authenticator, 1Password…) e digite o
                    código de 6 dígitos que ele mostra.
                  </Typography>
                  <Box sx={{ display: "flex", justifyContent: "center", my: 2 }}>
                    {qr && <Box component="img" src={qr} alt="QR code do app autenticador" sx={{ width: 200, height: 200, borderRadius: 1, bgcolor: "#fff" }} />}
                  </Box>
                  <Typography variant="caption" color="text.secondary" component="div" sx={{ textAlign: "center" }}>
                    Ou digite a chave: <Box component="code" sx={{ userSelect: "all", fontSize: 13 }}>{challenge.secret}</Box>
                  </Typography>
                </>
              ) : (
                <Typography variant="body2" color="text.secondary">
                  Digite o código de 6 dígitos do app autenticador.
                </Typography>
              )}
              <TextField
                label={recovering ? "Código de recuperação" : "Código"}
                fullWidth
                required
                autoFocus
                margin="normal"
                autoComplete="one-time-code"
                value={code}
                onChange={(e) => setCode(recovering ? e.target.value.slice(0, 24) : e.target.value.replace(/\D/g, "").slice(0, 6))}
                slotProps={{
                  htmlInput: recovering ? { autoCapitalize: "none", spellCheck: false } : { inputMode: "numeric", pattern: "[0-9]{6}", style: { letterSpacing: 6, fontSize: 20 } },
                  input: { startAdornment: <InputAdornment position="start"><PhonelinkLockOutlined /></InputAdornment> },
                }}
              />
              <Button type="submit" fullWidth variant="contained" size="large" disabled={busy || (recovering ? code.replace(/[- ]/g, "").length !== 10 : code.length !== 6)} sx={{ mt: 2 }}>
                {busy ? "Verificando…" : recovering ? "Configurar novo autenticador" : "Entrar"}
              </Button>
              {nextPlatform && challenge.step === "totp" && (
                <Button fullWidth disabled={busy} onClick={() => { setCode(""); setRecover(!recover); }}>
                  {recovering ? "Usar aplicativo autenticador" : "Usar código de recuperação"}
                </Button>
              )}
              <Box sx={{ textAlign: "center", mt: 2 }}>
                <Link component="button" type="button" variant="body2" onClick={() => setChallenge(null)}>
                  Voltar
                </Link>
              </Box>
            </Box>
          )}
        </CardContent>
      </Card>
    </Box>
  );
};
