# S2-SP1 PREREG — self-play training loop (frozen before implementation)

Registered: 2027-01-02, lane qp-attax0593-1032, item q-attax-0593.
This file is the fixed contract. Changing any value below requires a new
PREREG under a new item id; values here are never edited retroactively.

## Scope
- Self-play ONLY: the current attax profile plays against frozen snapshots
  of itself drawn from the frozen pool. No games against Sold Slear, no
  champion-gate games, no SPSA (SPSA stays HALT).
- Isolated under `tools/s2-lab/selfplay/`, default OFF. Nothing in
  `src/` imports this directory. The loop runs only when BOTH the config
  flag `enabled: true` is set in a caller-supplied config object AND the
  environment variable `ATTAX_S2_SP1=1` is present.

## Fixed parameters
- Pool: at most 8 frozen snapshots (`POOL_MAX = 8`). A snapshot is the
  profile JSON plus its sha256; snapshots are immutable once added
  (append-only pool file, hash verified on load).
- Pairing: round-robin, learner vs each pool snapshot, both seats,
  seat order fixed by game index parity (even = learner left).
- Seeds: self-play training seeds are the fixed arithmetic band
  `seed = 700001 + gameIndex` (training-only band, disjoint from tuning
  seeds 2001+, headline seeds 1001-1200, and every gate seed band).
  This band is declared here, in advance; the loop never draws seeds
  from anywhere else and never re-rolls a seed for any reason.
- Games per iteration: `GAMES_PER_ITERATION = 16` (2 per pool snapshot
  at full pool, both seats). An iteration runs exactly this many games
  or stops at the first infrastructure error record.
- Provisional W: `W_prov = wins / (wins + losses)` over finished games
  only; draws and unfinished games are counted and reported separately,
  never silently dropped. Every record carries `provisional: true`,
  the sample size `n`, and `source: "s2-sp1-selfplay"`.
- Bar: the Sold Slear gate bar stays W = 0.90 on fresh gate seeds.
  A provisional self-play W is NOT evidence toward that bar and must
  never be reported as such.

## Prohibited
- GPU runs, new gate-seed consumption, SPSA restart, re-rolls,
  retroactive PREREG edits, importing this module from shipping code.
