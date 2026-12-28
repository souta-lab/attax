/**
 * Shipped bot defaults, vendored from src/ai/bot/fighter.ts in Phase C
 * (2026-11-19) when the TS search was removed. The GPU driver reads
 * BOT_DEFAULTS.width as the beam width a profile must resolve to. The
 * default stays the shipped width 96; since q-attax-0120 the GPU engine
 * is width-parameterized and the lab also accepts the registered width
 * 192 (anything else is refused).
 */
export const BOT_DEFAULTS = { preview: 5, width: 96 } as const;
