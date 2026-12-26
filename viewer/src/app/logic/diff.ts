// Which characters changed between two texts, such as a customer name as sent and as stored.

/** A run of characters: in both texts, only in the expected one, or only in the actual one. */
export interface DiffPart {
  text: string;
  change: 'same' | 'removed' | 'added';
}

/**
 * Compares two texts character by character. Characters are code points, so an emoji is one
 * character and a combining accent is its own. The longest common subsequence is kept as "same";
 * the rest was removed from the expected text or added in the actual one.
 */
export function diffChars(expected: string, actual: string): DiffPart[] {
  const a = Array.from(expected);
  const b = Array.from(actual);
  // common[i][j] is how many characters a[i..] and b[j..] can keep in common.
  const common = Array.from({ length: a.length + 1 }, () => new Array<number>(b.length + 1).fill(0));
  for (let i = a.length - 1; i >= 0; i--)
    for (let j = b.length - 1; j >= 0; j--)
      common[i][j] = a[i] === b[j] ? common[i + 1][j + 1] + 1 : Math.max(common[i + 1][j], common[i][j + 1]);

  const parts: DiffPart[] = [];
  const push = (text: string, change: DiffPart['change']) => {
    const last = parts.at(-1);
    if (last?.change === change) last.text += text;
    else parts.push({ text, change });
  };
  let i = 0;
  let j = 0;
  while (i < a.length && j < b.length) {
    if (a[i] === b[j]) {
      push(a[i], 'same');
      i++;
      j++;
    } else if (common[i + 1][j] >= common[i][j + 1]) push(a[i++], 'removed');
    else push(b[j++], 'added');
  }
  while (i < a.length) push(a[i++], 'removed');
  while (j < b.length) push(b[j++], 'added');
  return parts;
}
