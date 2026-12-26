import { diffChars } from './diff';

describe('which characters of a name changed', () => {
  it('marks only the replaced characters of a best-fit conversion', () => {
    expect(diffChars('Łukasz Wiśniewski', 'Lukasz Wisniewski')).toEqual([
      { text: 'Ł', change: 'removed' },
      { text: 'L', change: 'added' },
      { text: 'ukasz Wi', change: 'same' },
      { text: 'ś', change: 'removed' },
      { text: 's', change: 'added' },
      { text: 'niewski', change: 'same' },
    ]);
  });

  it('treats an emoji as one character and a combining accent as its own', () => {
    expect(diffChars('Ana 🌻', 'Ana ??')).toEqual([
      { text: 'Ana ', change: 'same' },
      { text: '🌻', change: 'removed' },
      { text: '??', change: 'added' },
    ]);
    expect(diffChars('Rene\u0301e', 'Rene´e')).toEqual([
      { text: 'Rene', change: 'same' },
      { text: '\u0301', change: 'removed' },
      { text: '´', change: 'added' },
      { text: 'e', change: 'same' },
    ]);
  });

  it('shows a trimmed space, and nothing when the names are equal', () => {
    expect(diffChars(' Siân ', 'Siân')).toEqual([
      { text: ' ', change: 'removed' },
      { text: 'Siân', change: 'same' },
      { text: ' ', change: 'removed' },
    ]);
    expect(diffChars('王芳', '王芳')).toEqual([{ text: '王芳', change: 'same' }]);
    expect(diffChars('王芳', '??')).toEqual([{ text: '王芳', change: 'removed' }, { text: '??', change: 'added' }]);
  });
});
