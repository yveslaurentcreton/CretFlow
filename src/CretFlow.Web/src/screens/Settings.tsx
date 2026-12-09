import { useEffect, useState } from 'react';
import { getVersion } from '../api/settings';
import { t } from '../messages/messages';

export function Settings() {
  const [version, setVersion] = useState<string | null>();

  useEffect(() => {
    let current = true;
    getVersion().then(
      (answer) => current && setVersion(answer.version),
      () => current && setVersion(null),
    );
    return () => {
      current = false;
    };
  }, []);

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{t('nav.settings')}</h1>
          <p>{t('screen.settings.intro')}</p>
        </div>
      </div>
      <div className="settings">
        <section className="card set-section">
          <header>
            <h2>{t('settings.about.title')}</h2>
          </header>
          <dl className="kv">
            <dt>{t('settings.about.version')}</dt>
            <dd>{version === null ? t('settings.about.unknown') : version}</dd>
          </dl>
        </section>
      </div>
    </div>
  );
}
