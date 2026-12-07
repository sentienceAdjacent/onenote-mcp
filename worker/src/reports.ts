// The short record the Worker keeps for each report it files (entry 5 writes it; this entry reads it), so a
// report's page still finds it after triage removes its from-site label.
// KV key report:<n>, value {v:1, number, filed}. Every KV failure is caught.

export interface ReportRecord {
  v: 1;
  number: number;
  /** ISO time the site filed the report. */
  filed: string;
}

export function reportRecordKey(number: number): string {
  return 'report:' + number;
}

/** The record for report n, or null when there is none, KV is absent, or KV fails. */
export async function readReportRecord(kv: KVNamespace | undefined, number: number): Promise<ReportRecord | null> {
  if (!kv) return null;
  try {
    const value = (await kv.get(reportRecordKey(number), 'json')) as ReportRecord | null;
    if (!value || value.v !== 1 || value.number !== number || typeof value.filed !== 'string') return null;
    return value;
  } catch {
    return null;
  }
}

/** Stores the record for report n. Returns false when KV is absent or fails; it never throws. */
export async function writeReportRecord(
  kv: KVNamespace | undefined,
  number: number,
  filed: string = new Date().toISOString(),
): Promise<boolean> {
  if (!kv) return false;
  try {
    const record: ReportRecord = { v: 1, number, filed };
    await kv.put(reportRecordKey(number), JSON.stringify(record));
    return true;
  } catch {
    return false;
  }
}
