import type { UserView } from '@/api/types';
import { getInitials } from '@/lib/helpers';
import { cn } from '@/lib/utils';
import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar';

/** The avatar of a user (the thumbnail of 320 px), or the initials of the name. */
export function UserAvatar({ user, className }: { user: Pick<UserView, 'name' | 'avatarThumbUrl'> | null | undefined; className?: string }) {
  return (
    <Avatar className={cn('size-9', className)}>
      {user?.avatarThumbUrl && <AvatarImage src={user.avatarThumbUrl} alt="" />}
      <AvatarFallback className="bg-primary/10 text-xs font-semibold text-primary">{getInitials(user?.name ?? '?', 2)}</AvatarFallback>
    </Avatar>
  );
}
