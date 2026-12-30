/**
 * gamma-width.ts — γ (gamma) pregate P0: band classification, width
 * selection and the sidecar instrument.
 *
 * Design of record: night-queue/disp-attax0310-0524/RESULT.md §2
 * (sidecar instrument) and §4 (handoff), which supersede the width-64
 * parts of qp-attax0309-0457 §3.2. Summary of the fixed points:
 *
 * - The persistent host (pfserve) accepts exactly the widths
 *   {48, 96, 192}. 64 is NOT accepted: G=64 breaks the shader-side
 *   grid barrier (gsize = G/12 groups of 12; 64/12 truncates and
 *   workgroups 60-63 land on the barrier's own counter cell —
 *   RESULT §1.3). 128 is rejected for the same equal-split reason
 *   (128 is not a multiple of 12). Any other width is rejected too.
 * - γ′ (gamma prime, band B at width 64) is out of scope for this
 *   pregate (RESULT §3); it is not implemented here.
 * - Band classification is a pure function of (pending, locks) read
 *   at the same instant as the trace's pendingBefore / lockIndex.
 *   It must not depend on intermediate candidate enumeration.
 * - The sidecar is a JSONL instrument written by the lab driver (the
 *   only side that knows lockIndex; the 108-word decision record has
 *   no lockIndex field). `applied_width` records the width variable
 *   actually handed to the host request, never an intended width.
 * - EQ runs flush every line (a missing line after a crash counts as
 *   a mismatch). Bench runs disable the sidecar entirely: bench wall
 *   time is the price under measurement and must not carry per-line
 *   I/O (RESULT §2.3).
 */

import { appendFileSync } from "node:fs";

/** Widths the persistent host accepts after P0 (RESULT §4-1). */
export const ACCEPTED_WIDTHS = [48, 96, 192] as const;
export type AcceptedWidth = (typeof ACCEPTED_WIDTHS)[number];

export function isAcceptedWidth(w: number): w is AcceptedWidth {
  return (ACCEPTED_WIDTHS as readonly number[]).includes(w);
}

/** Fail-closed width gate: anything outside {48, 96, 192} is refused. */
export function assertAcceptedWidth(w: number, source: string): AcceptedWidth {
  if (!isAcceptedWidth(w)) {
    throw new Error(
      `${source}: beam width ${w} is not accepted — the persistent host ` +
        `accepts exactly {${ACCEPTED_WIDTHS.join(", ")}} after the γ P0 ` +
        `extension (64 is excluded by the G/12 grid-barrier seat and 128 ` +
        `is not a multiple of 12; see disp-attax0310-0524/RESULT.md §1)`,
    );
  }
  return w;
}

export type GammaBand = "pending" | "locks_only" | "B" | "C" | "pending0_unresolved";

/**
 * Band classification (RESULT §2.2; positive control: classify_gamma.py
 * in qp-attax0309-0457, full-corpus agreement n=34,713).
 *
 * `locks === null` is only meaningful for corpus replay, where the
 * fixed corpus carries no lockIndex: pending > 0 still resolves, and
 * pending === 0 degrades to "pending0_unresolved" (γ width is still
 * determined — 48 — but the row cannot certify a γ′ band).
 * Negative inputs are invalid and fail closed.
 */
export function classifyGammaBand(pending: number, locks: number | null): GammaBand {
  if (!Number.isInteger(pending) || pending < 0) {
    throw new Error(`gamma classification: invalid pending ${pending} (fail-closed)`);
  }
  if (pending > 0) return "pending";
  if (locks === null) return "pending0_unresolved";
  if (!Number.isInteger(locks) || locks < 0) {
    throw new Error(`gamma classification: invalid locks ${locks} (fail-closed)`);
  }
  if (locks >= 10 && locks <= 39) return "locks_only";
  if (locks <= 9) return "B";
  return "C";
}

/** γ width per band (RESULT §2.2): pending → 192, everything else → 48. */
export function gammaWidthForBand(band: GammaBand): AcceptedWidth {
  return band === "pending" ? 192 : 48;
}

/** Single-source selection: classify, then map to the γ width. */
export function selectGammaWidth(pending: number, locks: number | null): {
  band: GammaBand;
  width: AcceptedWidth;
} {
  const band = classifyGammaBand(pending, locks);
  return { band, width: gammaWidthForBand(band) };
}

export type SidecarMode = "gamma" | "fixed96";

export interface SidecarRow {
  v: 1;
  run_id: string;
  mode: SidecarMode;
  /** Corpus record number 0..179 in replay runs; null in live matches. */
  record: number | null;
  /** Decision sequence number within the run, 0-based. */
  seq: number;
  pending: number;
  locks: number | null;
  band: GammaBand;
  applied_width: AcceptedWidth;
}

/**
 * Append-only sidecar writer. `enabled=false` is the bench form: the
 * recorder accepts calls and writes nothing (RESULT §2.3). In EQ
 * form every row is appended synchronously (flush per decision).
 * In live mode a null locks is an instrument defect: the recorder
 * throws rather than emitting an uncertifiable row (RESULT §2.3 —
 * the run is failed, never guessed through).
 */
export class GammaSidecarRecorder {
  private seq = 0;
  constructor(
    private readonly opts: {
      path: string;
      runId: string;
      mode: SidecarMode;
      enabled: boolean;
      live: boolean;
    },
  ) {}

  get rowsWritten(): number {
    return this.seq;
  }

  record(input: {
    pending: number;
    locks: number | null;
    record?: number | null;
    /** The width variable actually handed to the host request. */
    appliedWidth: AcceptedWidth;
  }): SidecarRow {
    const band = classifyGammaBand(input.pending, input.locks);
    if (this.opts.live && input.locks === null) {
      throw new Error(
        "gamma sidecar: locks is null in live mode — instrument defect, run failed (no guessing)",
      );
    }
    const row: SidecarRow = {
      v: 1,
      run_id: this.opts.runId,
      mode: this.opts.mode,
      record: input.record ?? null,
      seq: this.seq,
      pending: input.pending,
      locks: input.locks,
      band,
      applied_width: input.appliedWidth,
    };
    this.seq += 1;
    if (this.opts.enabled) {
      appendFileSync(this.opts.path, `${JSON.stringify(row)}\n`, "utf8");
    }
    return row;
  }
}

/**
 * EQ-γ3(b) collation for γ (RESULT §2.4): a corpus-replay sidecar
 * must hold exactly `expectedRows` rows whose record numbers cover
 * 0..expectedRows-1 with no duplicates, and every row's applied
 * width must equal the γ prediction (which closes on pending alone,
 * so locks:null rows are collatable for γ). Returns the mismatch
 * count; 0 is the pass shape.
 */
export function verifyGammaSidecar(
  rows: readonly SidecarRow[],
  expectedRows = 180,
): { mismatches: number; problems: string[] } {
  const problems: string[] = [];
  if (rows.length !== expectedRows) {
    problems.push(`sidecar has ${rows.length} rows, expected exactly ${expectedRows}`);
  }
  const seen = new Set<number>();
  let mismatches = 0;
  for (const row of rows) {
    if (row.record === null || row.record < 0 || row.record >= expectedRows) {
      problems.push(`seq ${row.seq}: record ${row.record} outside 0..${expectedRows - 1}`);
      mismatches += 1;
      continue;
    }
    if (seen.has(row.record)) {
      problems.push(`record ${row.record} duplicated (seq ${row.seq})`);
      mismatches += 1;
    }
    seen.add(row.record);
    const predicted = gammaWidthForBand(classifyGammaBand(row.pending, row.locks));
    if (row.applied_width !== predicted) {
      problems.push(
        `record ${row.record}: applied_width ${row.applied_width} != γ prediction ${predicted}`,
      );
      mismatches += 1;
    }
  }
  if (seen.size !== expectedRows) {
    problems.push(`records cover ${seen.size}/${expectedRows} distinct values`);
  }
  return { mismatches, problems };
}
