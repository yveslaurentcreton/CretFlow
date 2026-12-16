import { describe, expect, it } from 'vitest';
import { docsBase, guideUrl } from './docs';

describe('docs', () => {
  it.each([
    ['1.2.3', 'https://github.com/yveslaurentcreton/CretFlow/blob/v1.2.3/docs/'],
    ['0.0.0-dev', 'https://github.com/yveslaurentcreton/CretFlow/blob/main/docs/'],
    ['0.0.0', 'https://github.com/yveslaurentcreton/CretFlow/blob/main/docs/'],
    [undefined, 'https://github.com/yveslaurentcreton/CretFlow/blob/main/docs/'],
  ])('docsBase_Version%s_LinksToTheMatchingDocs', (version, expected) => {
    // Act
    const base = docsBase(version);

    // Assert
    expect(base).toBe(expected);
  });

  it('guideUrl_Section_AddsTheAnchor', () => {
    // Act
    const url = guideUrl(docsBase('1.2.3'), 'microsoft365-setup.md', 'what-to-ask-the-tenants-administrator');

    // Assert
    expect(url).toBe('https://github.com/yveslaurentcreton/CretFlow/blob/v1.2.3/docs/microsoft365-setup.md#what-to-ask-the-tenants-administrator');
  });
});
