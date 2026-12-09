import { useEffect, useState } from 'react';
import { getSession, type Owner, type Session } from '../api/session';
import { getSetupStatus } from '../api/setup';
import { t } from '../messages/messages';
import { Setup } from '../screens/Setup';
import { SignIn } from '../screens/SignIn';
import { Unavailable } from '../screens/Unavailable';
import { Shell } from './Shell';

type SessionState =
  | { kind: 'checking' }
  | { kind: 'signed-in'; owner: Owner }
  | { kind: 'signed-out' }
  | { kind: 'setup' }
  | { kind: 'unavailable' };

// Nothing but the first-start or sign-in screen is shown until the server confirms a session.
export function App() {
  const [session, setSession] = useState<SessionState>({ kind: 'checking' });

  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    checkSession().then(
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
    case 'setup':
      return <Setup onDone={checkAgain} />;
    case 'signed-out':
      return <SignIn onSignedIn={checkAgain} />;
    case 'unavailable':
      return <Unavailable onRetry={checkAgain} />;
    case 'signed-in':
      return <Shell owner={session.owner} onSessionEnded={checkAgain} />;
  }
}

// Without a session, the server says whether the owner still has to be created.
async function checkSession(): Promise<Session | { kind: 'setup' }> {
  const session = await getSession();
  if (session.kind === 'signed-in') {
    return session;
  }

  return (await getSetupStatus()) === 'open' ? { kind: 'setup' } : session;
}
