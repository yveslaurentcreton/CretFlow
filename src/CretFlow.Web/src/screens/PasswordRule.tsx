import { Icon } from '../app/Icon';
import { t } from '../messages/messages';

export const passwordMinimumLength = 12;

export function meetsPasswordRule(password: string): boolean {
  return password.length >= passwordMinimumLength;
}

export function PasswordRule({ password, id }: { password: string; id: string }) {
  return (
    <ul className="reqs" id={id}>
      <li className={meetsPasswordRule(password) ? 'ok' : undefined}>
        <Icon name="check" size="xs" />
        {t('password.rule', { length: passwordMinimumLength })}
      </li>
    </ul>
  );
}
