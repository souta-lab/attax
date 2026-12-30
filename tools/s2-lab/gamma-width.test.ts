import { describe, expect, test } from "bun:test";
import { mkdtempSync, readFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

import {
  ACCEPTED_WIDTHS,
  GammaSidecarRecorder,
  type SidecarRow,
  assertAcceptedWidth,
  classifyGammaBand,
  selectGammaWidth,
  verifyGammaSidecar,
} from "./gamma-width.js";

describe("γ P0 width acceptance (disp-attax0310-0524/RESULT.md §4-1)", () => {
  test("accepted set is exactly {48, 96, 192}", () => {
    expect([...ACCEPTED_WIDTHS]).toEqual([48, 96, 192]);
    for (const w of ACCEPTED_WIDTHS) expect(assertAcceptedWidth(w, "test")).toBe(w);
  });

  test("64 is excluded and 128 stays rejected", () => {
    expect(() => assertAcceptedWidth(64, "test")).toThrow("64 is not accepted");
    expect(() => assertAcceptedWidth(128, "test")).toThrow("128 is not accepted");
    expect(() => assertAcceptedWidth(72, "test")).toThrow("not accepted");
    expect(() => assertAcceptedWidth(0, "test")).toThrow("not accepted");
  });
});

describe("γ band classification (§2.2)", () => {
  test("band boundaries", () => {
    expect(classifyGammaBand(1, 0)).toBe("pending");
    expect(classifyGammaBand(5, null)).toBe("pending");
    expect(classifyGammaBand(0, 10)).toBe("locks_only");
    expect(classifyGammaBand(0, 39)).toBe("locks_only");
    expect(classifyGammaBand(0, 0)).toBe("B");
    expect(classifyGammaBand(0, 9)).toBe("B");
    expect(classifyGammaBand(0, 40)).toBe("C");
    expect(classifyGammaBand(0, 1000)).toBe("C");
    expect(classifyGammaBand(0, null)).toBe("pending0_unresolved");
  });

  test("γ widths: pending → 192, all other bands → 48", () => {
    expect(selectGammaWidth(3, 55)).toEqual({ band: "pending", width: 192 });
    expect(selectGammaWidth(0, 20).width).toBe(48);
    expect(selectGammaWidth(0, 4).width).toBe(48);
    expect(selectGammaWidth(0, 90).width).toBe(48);
    expect(selectGammaWidth(0, null).width).toBe(48);
  });

  test("invalid inputs fail closed", () => {
    expect(() => classifyGammaBand(-1, 0)).toThrow("fail-closed");
    expect(() => classifyGammaBand(0, -1)).toThrow("fail-closed");
  });
});

describe("γ sidecar instrument (§2.3/§2.4)", () => {
  test("EQ recorder writes one JSONL row per decision; verifier passes a synthetic 180-record replay", () => {
    const dir = mkdtempSync(path.join(tmpdir(), "gamma-sidecar-"));
    const file = path.join(dir, "sidecar.jsonl");
    const rec = new GammaSidecarRecorder({
      path: file,
      runId: "unit-replay",
      mode: "gamma",
      enabled: true,
      live: false,
    });
    for (let i = 0; i < 180; i++) {
      const pending = i % 3 === 0 ? 2 : 0;
      const { width } = selectGammaWidth(pending, null);
      rec.record({ pending, locks: null, record: i, appliedWidth: width });
    }
    const rows = readFileSync(file, "utf8")
      .trim()
      .split("\n")
      .map((l) => JSON.parse(l) as SidecarRow);
    expect(rows.length).toBe(180);
    expect(rows[0]).toMatchObject({ v: 1, run_id: "unit-replay", mode: "gamma", record: 0, seq: 0 });
    expect(verifyGammaSidecar(rows)).toEqual({ mismatches: 0, problems: [] });
  });

  test("verifier counts a wrong applied width and a missing record as mismatches", () => {
    const rows: SidecarRow[] = [];
    for (let i = 0; i < 179; i++) {
      rows.push({
        v: 1,
        run_id: "unit",
        mode: "gamma",
        record: i,
        seq: i,
        pending: 1,
        locks: 0,
        band: "pending",
        applied_width: i === 0 ? 48 : 192,
      });
    }
    const { mismatches, problems } = verifyGammaSidecar(rows);
    expect(mismatches).toBeGreaterThan(0);
    expect(problems.length).toBeGreaterThan(0);
  });

  test("bench form (enabled=false) writes nothing", () => {
    const dir = mkdtempSync(path.join(tmpdir(), "gamma-sidecar-bench-"));
    const file = path.join(dir, "sidecar.jsonl");
    const rec = new GammaSidecarRecorder({
      path: file,
      runId: "unit-bench",
      mode: "gamma",
      enabled: false,
      live: false,
    });
    rec.record({ pending: 1, locks: 3, record: 0, appliedWidth: 192 });
    expect(rec.rowsWritten).toBe(1);
    expect(() => readFileSync(file, "utf8")).toThrow();
  });

  test("live mode with null locks is an instrument defect, not a guess", () => {
    const rec = new GammaSidecarRecorder({
      path: "/nonexistent/sidecar.jsonl",
      runId: "unit-live",
      mode: "gamma",
      enabled: false,
      live: true,
    });
    expect(() => rec.record({ pending: 0, locks: null, appliedWidth: 48 })).toThrow(
      "instrument defect",
    );
  });
});
