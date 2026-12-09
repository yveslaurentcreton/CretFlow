import { useEffect, useState } from 'react';
import { getSession, type Owner } from '../api/session';
import { t } from '../messages/messages';
import { SignIn } from '../screens/SignIn';
import { Unavailable } from '../screens/Unavailable';
import { Shell } from './Shell';

type SessionState = { kind: 'checking' } | { kind: 'signed-in'; owner: Owner } | { kind: 'signed-out' } | { kind: 'unavailable' };

// Nothing but the sign-in screen is shown until the server confirms a session.
export function App() {
  const [session, setSession] = useState<SessionState>({ kind: 'checking' });

  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    getSession().then(
      (answer) => current && setSession(answer),
      () => current && setSession({ kind: 'unavailable' }),
    );
    return () => {
      current = false;
    };
  }, [attempt]);

  const checkAgain = () => {
    setSession({ kind: 'checking' });
    setAttempt(attempt + 1);
  };

  switch (session.kind) {
    case 'checking':
      return <div className="sr-only" role="status">{t('app.loading')}</div>;
    case 'signed-out':
      return <SignIn onSignedIn={checkAgain} />;
    case 'unavailable':
      return <Unavailable onRetry={checkAgain} />;
    case 'signed-in':
      return <Shell owner={session.owner} />;
  }
}
