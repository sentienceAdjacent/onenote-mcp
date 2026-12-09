// Cutting a pre-filled report field to its cap (ReportForm.astro). Caps count UTF-16 code units, as a browser's
// maxlength and the worker (worker/src/submit.ts CAPS) do, so a cut value is never over the worker's cap.

/**
 * The first `limit` UTF-16 code units of `value`, or one fewer when the last one kept would be the first half of a
 * surrogate pair (an emoji, say), so the cut never leaves half a character. A value within the limit is returned as is.
 */
export function cutToLimit(value: string, limit: number): string {
  if (value.length <= limit) return value;
  if (limit <= 0) return '';
  const last = value.charCodeAt(limit - 1);
  const end = last >= 0xd800 && last <= 0xdbff ? limit - 1 : limit;
  return value.slice(0, end);
}
