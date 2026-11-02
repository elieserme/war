import { forwardRef, useState } from 'react';
import { Eye, EyeOff } from 'lucide-react';
import { useT } from '@/i18n/i18n';
import { cn } from '@/lib/utils';
import { passwordStrength } from '@/shared/schemas';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';

/** A password field with the button to show it. */
export const PasswordInput = forwardRef<HTMLInputElement, React.ComponentProps<'input'>>(
  function PasswordInput({ className, ...props }, ref) {
    const [visible, setVisible] = useState(false);
    const t = useT();
    return (
      <div className="relative">
        <Input ref={ref} type={visible ? 'text' : 'password'} className={cn('pe-10', className)} {...props} />
        <Button
          type="button"
          variant="ghost"
          mode="icon"
          aria-label={visible ? t('auth.password.hide') : t('auth.password.show')}
          onClick={() => setVisible(!visible)}
          className="absolute end-0 top-0 h-full px-3 hover:bg-transparent"
        >
          {visible ? <EyeOff className="text-muted-foreground" /> : <Eye className="text-muted-foreground" />}
        </Button>
      </div>
    );
  },
);

const LEVELS = ['bg-border', 'bg-red-500', 'bg-amber-500', 'bg-blue-500', 'bg-green-500'] as const;

/** The strength of a new password: four bars and a word (02 §5.2 is the rule; this is a hint). */
export function PasswordStrength({ password }: { password: string }) {
  const t = useT();
  const score = passwordStrength(password);
  const labels = [
    '',
    t('auth.password.strength.weak'),
    t('auth.password.strength.fair'),
    t('auth.password.strength.good'),
    t('auth.password.strength.strong'),
  ];
  return (
    <div className="space-y-1" aria-live="polite">
      <div className="flex gap-1">
        {[1, 2, 3, 4].map((bar) => (
          <span key={bar} className={cn('h-1 flex-1 rounded-full', bar <= score ? LEVELS[score] : 'bg-border')} />
        ))}
      </div>
      {score > 0 && <p className="text-xs text-muted-foreground">{labels[score]}</p>}
    </div>
  );
}
