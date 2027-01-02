import { describe, expect, test } from "bun:test";
// @ts-ignore plain .mjs module under tools/
import { addSnapshot, aggregate, createPool, planIteration, runIteration, verifyPool, GAMES_PER_ITERATION, SEED_BASE } from "./selfplay.mjs";

const profileA = { weights: { a: 1, b: 2 } };
const profileB = { weights: { a: 3, b: 4 } };

describe("frozen pool", () => {
  test("snapshots are immutable and hash-verified", () => {
    const pool = addSnapshot(addSnapshot(createPool(), profileA), profileB);
    expect(pool.length).toBe(2);
    expect(verifyPool(pool)).toBe(true);
    expect(Object.isFrozen(pool[0])).toBe(true);
    expect(() => addSnapshot(pool, profileA)).toThrow("duplicate");
  });
  test("tampered snapshot fails verification", () => {
    const pool = addSnapshot(createPool(), profileA);
    const bad = [{ ...pool[0], profile: { weights: { a: 9, b: 9 } } }];
    expect(() => verifyPool(bad)).toThrow("hash mismatch");
  });
});

describe("pairing plan", () => {
  test("fixed PREREG seeds and both seats", () => {
    const pool = addSnapshot(addSnapshot(createPool(), profileA), profileB);
    const plan = planIteration(pool, 0);
    expect(plan.length).toBe(GAMES_PER_ITERATION);
    expect(plan[0].seed).toBe(SEED_BASE);
    expect(plan[0].learnerSide).toBe("left");
    expect(plan[1].learnerSide).toBe("right");
    expect(plan[1].opponentId).toBe("snap-1");
  });
});

describe("aggregation", () => {
  test("provisional W counts decisive finished games only, keeps n and source", () => {
    const agg = aggregate([
      { status: "finished", winner: "learner" },
      { status: "finished", winner: "learner" },
      { status: "finished", winner: "opponent" },
      { status: "finished", winner: null },
      { status: "unfinished", winner: null },
    ]);
    expect(agg.W).toBeCloseTo(2 / 3);
    expect(agg.n).toBe(5);
    expect(agg.draws).toBe(1);
    expect(agg.unfinished).toBe(1);
    expect(agg.provisional).toBe(true);
    expect(agg.source).toBe("s2-sp1-selfplay");
  });
});

describe("loop gating", () => {
  const pool = addSnapshot(createPool(), profileA);
  const stub = async () => ({ status: "finished", winner: "learner" });
  test("default OFF: no runner calls without both gates", async () => {
    let calls = 0;
    const counting = async () => { calls++; return stub(); };
    const off1 = await runIteration({ pool, runner: counting, config: {}, env: {} });
    const off2 = await runIteration({ pool, runner: counting, config: { enabled: true }, env: {} });
    const off3 = await runIteration({ pool, runner: counting, config: {}, env: { ATTAX_S2_SP1: "1" } });
    expect([off1.status, off2.status, off3.status]).toEqual(["disabled", "disabled", "disabled"]);
    expect(calls).toBe(0);
  });
  test("enabled: runs the planned iteration through the injected runner only", async () => {
    const out = await runIteration({ pool, runner: stub, config: { enabled: true }, env: { ATTAX_S2_SP1: "1" } });
    expect(out.status).toBe("ok");
    expect(out.n).toBe(GAMES_PER_ITERATION);
    expect(out.W).toBe(1);
    expect(out.records[0].seed).toBe(SEED_BASE);
  });
  test("stops at first error record", async () => {
    let calls = 0;
    const flaky = async () => (++calls === 3 ? { status: "error", winner: null } : stub());
    const out = await runIteration({ pool, runner: flaky, config: { enabled: true }, env: { ATTAX_S2_SP1: "1" } });
    expect(out.n).toBe(3);
  });
});
