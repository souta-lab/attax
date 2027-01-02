// S2-SP1 self-play training loop. Isolated, default OFF. See PREREG.md.
// Nothing in src/ imports this file. The match runner is injected by the
// caller, so this module itself never starts a game, a GPU run, or SPSA.
import { createHash } from "node:crypto";

export const POOL_MAX = 8;
export const GAMES_PER_ITERATION = 16;
export const SEED_BASE = 700001; // PREREG training-only band, see PREREG.md
export const SOURCE = "s2-sp1-selfplay";

export function profileHash(profile) {
  return createHash("sha256").update(JSON.stringify(profile)).digest("hex");
}

// --- Frozen pool -----------------------------------------------------------
// A pool is an append-only list of immutable snapshots {id, profile, sha256}.
// addSnapshot returns a NEW pool; the input pool and snapshots are frozen.
export function createPool() {
  return Object.freeze([]);
}

export function addSnapshot(pool, profile) {
  if (pool.length >= POOL_MAX) throw new Error(`pool is full (POOL_MAX=${POOL_MAX})`);
  const sha256 = profileHash(profile);
  if (pool.some((s) => s.sha256 === sha256)) throw new Error("duplicate snapshot");
  const snapshot = Object.freeze({
    id: `snap-${pool.length}`,
    profile: Object.freeze(structuredClone(profile)),
    sha256,
  });
  return Object.freeze([...pool, snapshot]);
}

export function verifyPool(pool) {
  for (const s of pool) {
    if (profileHash(s.profile) !== s.sha256) throw new Error(`snapshot ${s.id} hash mismatch`);
  }
  return true;
}

// --- Pairing (PREREG round-robin, both seats) -------------------------------
export function planIteration(pool, iteration) {
  if (pool.length === 0) throw new Error("empty pool");
  const plan = [];
  for (let g = 0; g < GAMES_PER_ITERATION; g++) {
    const opponent = pool[g % pool.length];
    plan.push({
      gameIndex: g,
      seed: SEED_BASE + iteration * GAMES_PER_ITERATION + g,
      opponentId: opponent.id,
      learnerSide: g % 2 === 0 ? "left" : "right",
    });
  }
  return plan;
}

// --- Aggregation ------------------------------------------------------------
// records: [{status, winner}] with winner "learner" | "opponent" | null.
// W_prov counts finished decisive games only; draws/unfinished are reported.
export function aggregate(records) {
  let wins = 0, losses = 0, draws = 0, unfinished = 0;
  for (const r of records) {
    if (r.status !== "finished") unfinished++;
    else if (r.winner === "learner") wins++;
    else if (r.winner === "opponent") losses++;
    else draws++;
  }
  const decisive = wins + losses;
  return {
    provisional: true,
    source: SOURCE,
    n: records.length,
    wins, losses, draws, unfinished,
    W: decisive === 0 ? null : wins / decisive,
  };
}

// --- Loop -------------------------------------------------------------------
// Disabled unless config.enabled === true AND env ATTAX_S2_SP1 === "1".
// runner: async (plannedGame, opponentSnapshot) => record (injected).
export async function runIteration({ pool, iteration = 0, config = {}, env = process.env, runner }) {
  if (config.enabled !== true || env.ATTAX_S2_SP1 !== "1") {
    return { provisional: true, source: SOURCE, status: "disabled", n: 0, records: [] };
  }
  if (typeof runner !== "function") throw new Error("runner injection is required");
  verifyPool(pool);
  const byId = new Map(pool.map((s) => [s.id, s]));
  const records = [];
  for (const game of planIteration(pool, iteration)) {
    const record = await runner(game, byId.get(game.opponentId));
    records.push({ seed: game.seed, opponentId: game.opponentId, learnerSide: game.learnerSide, ...record });
    if (record.status === "error") break; // PREREG: stop at first infra error
  }
  return { ...aggregate(records), status: "ok", iteration, records };
}
