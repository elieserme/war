import { ReactNode } from 'react';
import { Building2, KeyRound, LogOut, Monitor, Moon, ShieldCheck, Sun, UserCircle } from 'lucide-react';
import { useTheme } from 'next-themes';
import { Link, useNavigate } from 'react-router-dom';
import { useAuth } from '@/auth/auth-context';
import { useT } from '@/i18n/i18n';
import { formatCnpj } from '@/shared/documents';
import { roleLabel } from '@/shared/labels';
import { Badge } from '@/components/ui/badge';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuSub,
  DropdownMenuSubContent,
  DropdownMenuSubTrigger,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { UserAvatar } from '@/components/erp/user-avatar';

/** The menu of the user (06 §5, template: partials/topbar/user-dropdown-menu.tsx). */
export function UserDropdownMenu({ trigger }: { trigger: ReactNode }) {
  const t = useT();
  const navigate = useNavigate();
  const { user, company, roles, companies, logout } = useAuth();
  const { theme, setTheme } = useTheme();

  async function signOut() {
    await logout();
    navigate('/auth/signin', { replace: true });
  }

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>{trigger}</DropdownMenuTrigger>
      <DropdownMenuContent className="w-72" side="top" align="start">
        <div className="flex items-center gap-2.5 p-3">
          <UserAvatar user={user} />
          <div className="min-w-0">
            <div className="truncate text-sm font-semibold text-mono">{user?.name}</div>
            <div className="truncate text-xs text-muted-foreground">{user?.email}</div>
          </div>
        </div>
        <div className="mx-3 mb-2 rounded-md border border-border p-2.5">
          <div className="flex items-center gap-2 text-sm font-medium text-mono">
            <Building2 className="size-4 text-muted-foreground" />
            <span className="truncate">{company?.tradeName}</span>
          </div>
          <div className="mt-1 flex flex-wrap items-center gap-1 text-xs text-muted-foreground">
            {company && <span>{formatCnpj(company.cnpj)}</span>}
            {roles.map((role) => (
              <Badge key={role} variant="secondary" appearance="light" size="xs">
                {roleLabel(role)}
              </Badge>
            ))}
          </div>
        </div>

        <DropdownMenuSeparator />
        <DropdownMenuItem asChild>
          <Link to="/account/profile">
            <UserCircle /> {t('layout.user.profile')}
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link to="/account/security">
            <KeyRound /> {t('layout.user.security')}
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem asChild>
          <Link to="/account/sessions">
            <ShieldCheck /> {t('layout.user.sessions')}
          </Link>
        </DropdownMenuItem>
        {companies.length > 1 && (
          <DropdownMenuItem asChild>
            <Link to="/auth/select-company">
              <Building2 /> {t('layout.switchCompany')}
            </Link>
          </DropdownMenuItem>
        )}

        <DropdownMenuSub>
          <DropdownMenuSubTrigger>
            {theme === 'dark' ? <Moon /> : theme === 'light' ? <Sun /> : <Monitor />}
            {t('layout.user.theme')}
          </DropdownMenuSubTrigger>
          <DropdownMenuSubContent className="w-44">
            <DropdownMenuLabel>{t('layout.user.theme')}</DropdownMenuLabel>
            <DropdownMenuRadioGroup value={theme ?? 'system'} onValueChange={setTheme}>
              <DropdownMenuRadioItem value="light">
                <Sun /> {t('layout.user.themeLight')}
              </DropdownMenuRadioItem>
              <DropdownMenuRadioItem value="dark">
                <Moon /> {t('layout.user.themeDark')}
              </DropdownMenuRadioItem>
              <DropdownMenuRadioItem value="system">
                <Monitor /> {t('layout.user.themeSystem')}
              </DropdownMenuRadioItem>
            </DropdownMenuRadioGroup>
          </DropdownMenuSubContent>
        </DropdownMenuSub>

        <DropdownMenuSeparator />
        <DropdownMenuItem onSelect={signOut} className="text-destructive focus:text-destructive">
          <LogOut /> {t('layout.user.signout')}
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
