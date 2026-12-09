// Tests for src/cut.ts: node --test scripts/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cutToLimit } from '../src/cut.ts';

test('a value within the limit is unchanged', () => {
  assert.equal(cutToLimit('short', 10), 'short');
  assert.equal(cutToLimit('exactly10!', 10), 'exactly10!');
  assert.equal(cutToLimit('ab\u{1F600}', 4), 'ab\u{1F600}');
});

test('a plain value is cut at the limit', () => {
  assert.equal(cutToLimit('abcdefghij', 4), 'abcd');
});

test('an emoji straddling the limit is dropped whole, not split', () => {
  // 'abc' + U+1F600 (two code units, 3 and 4) + 'd': a limit of 4 would keep only the high surrogate.
  const value = 'abc\u{1F600}d';
  const cut = cutToLimit(value, 4);
  assert.equal(cut, 'abc');
  assert.ok(cut.length <= 4);
  assert.equal(cut, cut.toWellFormed());
});

test('an emoji that ends at the limit is kept', () => {
  assert.equal(cutToLimit('ab\u{1F600}cd', 4), 'ab\u{1F600}');
});
