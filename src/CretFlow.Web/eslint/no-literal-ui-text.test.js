import { ESLint, RuleTester } from 'eslint';
import tseslint from 'typescript-eslint';
import { describe, expect, it } from 'vitest';
import { noLiteralUiText } from './no-literal-ui-text.js';

RuleTester.describe = describe;
RuleTester.it = it;
RuleTester.itOnly = it.only;

const ruleTester = new RuleTester({
  languageOptions: {
    parser: tseslint.parser,
    parserOptions: { ecmaFeatures: { jsx: true } },
  },
});

ruleTester.run('no-literal-ui-text', noLiteralUiText, {
  valid: [
    { code: "const a = <h1>{t('overview.title')}</h1>;" },
    { code: "const a = <button aria-label={t('topbar.theme.toDark')} />;" },
    { code: 'const a = <p>{count}</p>;' },
    { code: 'const a = <span> · </span>;' },
    { code: 'const a = <div className="page-head" id="sign-in-user" />;' },
    { code: 'const a = <path d="M10 7h2.5a3 3 0 0 1 3 3v4" />;' },
    { code: "const label = 'not shown'; const a = <div data-state=\"open\" />;" },
  ],
  invalid: [
    { code: 'const a = <h1>Overview</h1>;', errors: [{ messageId: 'text' }] },
    { code: "const a = <p>{'Nothing here yet'}</p>;", errors: [{ messageId: 'text' }] },
    { code: 'const a = <p>{`Hello ${name}`}</p>;', errors: [{ messageId: 'text' }] },
    { code: "const a = <p>{busy ? 'Signing in' : t('signIn.submit')}</p>;", errors: [{ messageId: 'text' }] },
    { code: 'const a = <button aria-label="Close" />;', errors: [{ messageId: 'attribute' }] },
    { code: "const a = <img alt={'Logo'} />;", errors: [{ messageId: 'attribute' }] },
    { code: 'const a = <input placeholder="User name" title="Name" />;', errors: [{ messageId: 'attribute' }, { messageId: 'attribute' }] },
  ],
});

describe('lint configuration', () => {
  it('calculateConfigForFile_SourceFile_AppliesTheCatalogueRuleAsAnError', async () => {
    // Arrange
    const eslint = new ESLint();

    // Act
    const config = await eslint.calculateConfigForFile('src/screens/Overview.tsx');

    // Assert
    expect(config.rules['cretflow/no-literal-ui-text']).toEqual([2]);
  });

  it('lintText_LiteralTextInASourceFile_Fails', async () => {
    // Arrange
    const eslint = new ESLint();

    // Act
    const [result] = await eslint.lintText('export const a = <h1>Overview</h1>;\n', { filePath: 'src/screens/Example.tsx' });

    // Assert
    expect(result.messages.map((message) => message.ruleId)).toContain('cretflow/no-literal-ui-text');
  });
});
