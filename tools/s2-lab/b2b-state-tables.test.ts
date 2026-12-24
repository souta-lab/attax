// B2B-S1 contract tests (q-attax-0093): tab[171] b2bState 0 -> 90 enablement.
// CPU-only: no GPU device, no serve process, no match run, no seed use.
// The decider factory resolves config O before any engine process is
// spawned, so acceptance/refusal is observable without touching the GPU.
import { afterEach, describe, expect, test } from "bun:test";
import { createHash } from "node:crypto";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

import { PINNED_TABLES_SHA256, createGpuAttaxDecider } from "./gpu-player.js";
import { DEFAULT_STOCK_PARAMS } from "./stock.js";
import { DEFAULT_WEIGHTS } from "./weights.js";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const TABLES_PATH = path.resolve(HERE, "../../gpu/tables.bin");

function readTables(): { buf: Buffer; doubles: Float64Array } {
  const buf = readFileSync(TABLES_PATH);
  const doubles = new Float64Array(180);
  for (let i = 0; i < 180; i++) doubles[i] = buf.readDoubleLE(8 + i * 8);
  return { buf, doubles };
}

describe("gpu/tables.bin B2B-S1 pin", () => {
  test("format, b2bState slot and pinned sha256", () => {
    const { buf, doubles } = readTables();
    expect(buf.length).toBe(1448);
    expect(buf.subarray(0, 4).toString("ascii")).toBe("BT4M");
    expect(buf.readUInt32LE(4)).toBe(180);
    expect(doubles[171]).toBe(90.0);
    expect(DEFAULT_WEIGHTS.b2bState).toBe(90);
    const sha = createHash("sha256").update(buf).digest("hex");
    expect(sha).toBe(PINNED_TABLES_SHA256);
    expect(sha).toBe(
      "bf72aa5636c0983d0f2826ddcb1cb5a14d73f28eca8d46d132972a9edf666c30",
    );
  });

  test("every coefficient 145..179 matches config O; only 171 moved off 0", () => {
    const { doubles } = readTables();
    const w = DEFAULT_WEIGHTS;
    const boardOrder = [
      "maxHeight",
      "danger",
      "holes",
      "holeCover",
      "holeRows",
      "bumpiness",
      "bumpinessSq",
      "rowTransitions",
      "wellDepth",
      "extraWells",
      "tSlot",
    ] as const;
    const clearOrder = [
      "single",
      "double",
      "triple",
      "quad",
      "tspinMini",
      "tspinSingle",
      "tspinDouble",
      "tspinTriple",
      "perfectClear",
    ] as const;
    const expected: number[] = [
      ...boardOrder.map((k) => w.board[k]),
      ...clearOrder.map((k) => w.clear[k]),
      w.attack, // 165
      w.b2bBreak, // 166
      w.wastedT, // 167
      w.discount, // 168
      w.conversion, // 169
      0, // 170 dangerStep (not a lab Weights field; pinned 0 in config O)
      w.b2bState ?? 0, // 171 — the B2B-S1 lever
      0, // 172
      0, // 173
      0, // 174 miniSingleDelta slot
      0, // 175 miniDoubleDelta slot
      0, // 176 miniTripleDelta slot
      DEFAULT_STOCK_PARAMS.scale, // 177
      DEFAULT_STOCK_PARAMS.betaB, // 178
      DEFAULT_STOCK_PARAMS.betaR, // 179
    ];
    expect(expected.length).toBe(35);
    for (let i = 0; i < 35; i++) {
      expect(doubles[145 + i]).toBe(expected[i]);
    }
  });
});

describe("config O resolution gates b2bState", () => {
  const prevEnv = process.env.ATTAX_S2_STOCK_POTENTIAL;
  const dirs: string[] = [];
  afterEach(() => {
    if (prevEnv === undefined) delete process.env.ATTAX_S2_STOCK_POTENTIAL;
    else process.env.ATTAX_S2_STOCK_POTENTIAL = prevEnv;
    for (const d of dirs.splice(0)) rmSync(d, { recursive: true, force: true });
  });

  function profileFile(patch: Record<string, unknown>): string {
    const dir = mkdtempSync(path.join(tmpdir(), "attax-b2bs1-"));
    dirs.push(dir);
    const p = path.join(dir, "profile.json");
    writeFileSync(p, JSON.stringify(patch));
    return p;
  }

  test("default weights (b2bState=90) resolve to config O", async () => {
    process.env.ATTAX_S2_STOCK_POTENTIAL = "1";
    const decider = await createGpuAttaxDecider();
    decider.close();
  });

  test("profile with b2bState=90 resolves", async () => {
    process.env.ATTAX_S2_STOCK_POTENTIAL = "1";
    const decider = await createGpuAttaxDecider(profileFile({ b2bState: 90 }));
    decider.close();
  });

  test("profile with b2bState=0 is refused, naming b2bState", async () => {
    process.env.ATTAX_S2_STOCK_POTENTIAL = "1";
    await expect(
      createGpuAttaxDecider(profileFile({ b2bState: 0 })),
    ).rejects.toThrow("weights.b2bState is 0, config O requires 90");
  });
});
