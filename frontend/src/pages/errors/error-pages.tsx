import { Component, ErrorInfo, ReactNode } from 'react';
import { Construction, FileQuestion, ServerCrash } from 'lucide-react';
import { Link } from 'react-router-dom';
import { useT } from '@/i18n/i18n';
import { Button } from '@/components/ui/button';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';

function Message({ icon, title, description, action }: { icon: ReactNode; title: string; description: string; action?: ReactNode }) {
  return (
    <div className="flex grow flex-col items-center justify-center gap-3 px-5 py-16 text-center">
      <div className="text-muted-foreground [&_svg]:size-14">{icon}</div>
      <h1 className="text-xl font-semibold text-mono">{title}</h1>
      <p className="max-w-md text-sm text-secondary-foreground">{description}</p>
      {action}
    </div>
  );
}

/** A page of a later phase: the menu already points to it. */
export function ComingSoonPage() {
  const t = useT();
  return (
    <div className="container pb-5">
      <PageToolbar />
      <Message icon={<Construction />} title={t('errors.soon.title')} description={t('errors.soon.description')} />
    </div>
  );
}

export function NotFoundPage() {
  const t = useT();
  return (
    <Message
      icon={<FileQuestion />}
      title={t('errors.notFound.title')}
      description={t('errors.notFound.description')}
      action={
        <Button asChild>
          <Link to="/">{t('errors.backHome')}</Link>
        </Button>
      }
    />
  );
}

function CrashView() {
  const t = useT();
  return (
    <div className="flex min-h-screen w-full">
      <Message
        icon={<ServerCrash />}
        title={t('errors.crash.title')}
        description={t('errors.crash.description')}
        action={<Button onClick={() => window.location.reload()}>{t('errors.reload')}</Button>}
      />
    </div>
  );
}

/** A page that crashed (a bug): a message and a reload, not a blank screen. */
export class ErrorBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error(error, info.componentStack);
  }

  render() {
    return this.state.failed ? <CrashView /> : this.props.children;
  }
}
