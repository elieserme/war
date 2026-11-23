import { Building2, EllipsisVertical, KeyRound, LogOut, Monitor, Moon, ShieldCheck, Sun, UserCircle } from '@/components/icons';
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
  DropdownMenuGroup,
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
import { SidebarMenu, SidebarMenuButton, SidebarMenuItem, useSidebar } from '@/components/ui/sidebar';
import { UserAvatar } from '@/components/erp/user-avatar';

/** The user at the bottom of the sidebar and the menu of the account (06 §5). */
export function NavUser() {
  const t = useT();
  const navigate = useNavigate();
  const { isMobile, setOpenMobile } = useSidebar();
  const { user, company, roles, companies, logout } = useAuth();
  const { theme, setTheme } = useTheme();
  const close = () => isMobile && setOpenMobile(false);

  async function signOut() {
    await logout();
    navigate('/auth/signin', { replace: true });
  }

  return (
    <SidebarMenu>
      <SidebarMenuItem>
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <SidebarMenuButton size="lg" className="data-[state=open]:bg-sidebar-accent data-[state=open]:text-sidebar-accent-foreground" aria-label={t('layout.user.menu')}>
              <UserAvatar user={user} className="size-8 rounded-lg" />
              <div className="grid flex-1 text-start text-sm leading-tight">
                <span className="truncate font-medium">{user?.name}</span>
                <span className="truncate text-xs text-muted-foreground">{user?.email}</span>
              </div>
              <EllipsisVertical className="ms-auto size-4" />
            </SidebarMenuButton>
          </DropdownMenuTrigger>
          <DropdownMenuContent className="w-(--radix-dropdown-menu-trigger-width) min-w-64 rounded-lg" side={isMobile ? 'bottom' : 'right'} align="end" sideOffset={4}>
            <DropdownMenuLabel className="p-0 font-normal">
              <div className="flex items-center gap-2 px-1 py-1.5 text-start text-sm">
                <UserAvatar user={user} className="size-8 rounded-lg" />
                <div className="grid flex-1 text-start text-sm leading-tight">
                  <span className="truncate font-medium">{user?.name}</span>
                  <span className="truncate text-xs text-muted-foreground">{user?.email}</span>
                </div>
              </div>
            </DropdownMenuLabel>
            {company && (
              <div className="mx-1 mb-1 rounded-md border p-2">
                <div className="flex items-center gap-2 text-sm font-medium">
                  <Building2 className="size-4 text-muted-foreground" />
                  <span className="truncate">{company.tradeName}</span>
                </div>
                <div className="mt-1 flex flex-wrap items-center gap-1 text-xs text-muted-foreground">
                  <span>{formatCnpj(company.cnpj)}</span>
                  {roles.map((role) => (
                    <Badge key={role} variant="secondary">
                      {roleLabel(role)}
                    </Badge>
                  ))}
                </div>
              </div>
            )}
            <DropdownMenuSeparator />
            <DropdownMenuGroup>
              <DropdownMenuItem asChild>
                <Link to="/account/profile" onClick={close}>
                  <UserCircle /> {t('layout.user.profile')}
                </Link>
              </DropdownMenuItem>
              <DropdownMenuItem asChild>
                <Link to="/account/security" onClick={close}>
                  <KeyRound /> {t('layout.user.security')}
                </Link>
              </DropdownMenuItem>
              <DropdownMenuItem asChild>
                <Link to="/account/sessions" onClick={close}>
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
            </DropdownMenuGroup>
            <DropdownMenuSeparator />
            <DropdownMenuItem variant="destructive" onSelect={signOut}>
              <LogOut /> {t('layout.user.signout')}
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </SidebarMenuItem>
    </SidebarMenu>
  );
}
