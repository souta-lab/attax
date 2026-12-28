/**
 * Unit and static tests for q-attax-0121: run-match.mjs settings.attaxWidth
 * must record the resolved beam width from gpu-player's resolveConfigO
 * (profile.width ?? BOT_DEFAULTS.width, identical to ATTAX_GPU_WIDTH), not a
 * hardcoded 96 literal and not derived from lab.mjs's champion profile.
 */
import { describe, expect, test } from "bun:test";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

import {
  createDefaultGpuDecider,
  createDefaultPersistentGpuDecider,
  createGpuAttaxDecider,
  createPersistentGpuAttaxDecider,
  type GpuDecider,
} from "./gpu-player.js";
import { wrapGpuDecider } from "./lab-decision.js";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const RUN_MATCH_PATH = path.join(HERE, "run-match.mjs");

const ENV_KEYS = [
  "ATTAX_S2_PROFILE",
  "ATTAX_S2_STOCK_POTENTIAL",
  "ATTAX_S2_SOLVENCY",
  "ATTAX_S2_SOLVENCY_MODE",
  "ATTAX_S2_DIVERSE",
  "ATTAX_S2_GARBAGE_SCENARIOS",
] as const;

function withCleanEnv<T>(fn: () => Promise<T>): Promise<T> {
  const saved = new Map<string, string | undefined>();
  for (const k of ENV_KEYS) {
    saved.set(k, process.env[k]);
    delete process.env[k];
  }
  return fn().finally(() => {
    for (const [k, v] of saved) {
      if (v === undefined) delete process.env[k];
      else process.env[k] = v;
    }
  });
}

function mockGpuDecider(width: number): GpuDecider {
  return {
    width,
    decide: () => null,
    decideAsync: async () => null,
    close: () => {},
  };
}

describe("attaxWidth recording (q-attax-0121)", () => {
  test("gpu-player deciders expose resolved width from resolveConfigO (default 96 and profile 96)", async () => {
    await withCleanEnv(async () => {
      process.env.ATTAX_S2_STOCK_POTENTIAL = "1";
      const basic = await createDefaultGpuDecider();
      const persistent = await createDefaultPersistentGpuDecider();
      expect(basic.width).toBe(96);
      expect(persistent.width).toBe(96);
      expect(wrapGpuDecider(basic).width).toBe(96);
      expect(wrapGpuDecider(persistent).width).toBe(96);
      basic.close();
      persistent.close();

      const dir = mkdtempSync(path.join(tmpdir(), "attax-w96-prof-"));
      try {
        const profPath = path.join(dir, "w96.json");
        writeFileSync(profPath, JSON.stringify({ width: 96 }));
        const b2 = await createGpuAttaxDecider(profPath);
        const p2 = await createPersistentGpuAttaxDecider(profPath);
        expect(b2.width).toBe(96);
        expect(p2.width).toBe(96);
        b2.close();
        p2.close();
      } finally {
        rmSync(dir, { recursive: true, force: true });
      }
    });
  });

  test("wrapGpuDecider preserves candidate width 192 for screen jsonl record (distinct from champion profile)", () => {
    const wrapped96 = wrapGpuDecider(mockGpuDecider(96));
    const wrapped192 = wrapGpuDecider(mockGpuDecider(192));
    expect(wrapped96.width).toBe(96);
    expect(wrapped192.width).toBe(192);

    // Simulate the screen jsonl settings projection in run-match.mjs:
    // championProfile is unrelated (cc2-s2-champion has no beam width).
    const championProfile = { profileId: "f14-leaf-conversion-gated-b/1" };
    const line192 = JSON.stringify({
      schema: "attax-s2-lab/1",
      settings: {
        championProfile,
        attaxWidth: wrapped192.width,
      },
    });
    const parsed = JSON.parse(line192);
    expect(parsed.settings.attaxWidth).toBe(192);
    expect("width" in parsed.settings.championProfile).toBe(false);
  });

  test("run-match.mjs has no hardcoded attaxWidth: 96 and derives it from attax.width after constructing attax before engineInfo", () => {
    const src = readFileSync(RUN_MATCH_PATH, "utf8");
    expect(src).not.toMatch(/\battaxWidth\s*:\s*96\b/);
    expect(src).toMatch(/\battaxWidth\s*:\s*attax\.width\b/);
    expect(src).not.toMatch(/\battaxWidth\s*:\s*profile\b/);

    const attaxCreateIdx = src.indexOf("const attax = wrapGpuDecider(");
    const engineInfoIdx = src.indexOf("const engineInfo = persistent");
    expect(attaxCreateIdx).toBeGreaterThan(-1);
    expect(engineInfoIdx).toBeGreaterThan(-1);
    expect(attaxCreateIdx).toBeLessThan(engineInfoIdx);
  });
});
