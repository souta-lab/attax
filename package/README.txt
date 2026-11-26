<Attax for PPT — AttaxPpt>

Attax (the GPU search engine "pfserve") playing Puyo Puyo Tetris (Steam)
and Puyo Puyo Tetris 2 through a virtual Xbox 360 controller — the same
form as Hoiko: the game state is read from the game's memory, and moves
are played on a virtual pad. Offline play only: the program checks and
refuses to run while the game is online. Use at your own risk.

# Files
[exe]
 AttaxPpt.exe            the adapter
[lib]
 ScpDriverInterface.dll  virtual Xbox 360 controller library (mogzol v1.1)
[brain]
 pfserve.exe             the Attax GPU engine (Vulkan)
 pfl_r15_serve.spv       engine shader
 tables.bin              engine evaluation tables
[config]
 attax-ppt.ini           player / game / speed settings
[readme]
 README.txt

# Before first run
1. Install the SCP Virtual Bus driver (the same driver Hoiko uses).
   Download ScpDriverInterface v1.1 and run "Driver Installer":
   https://github.com/mogzol/ScpDriverInterface/releases/download/1.1/ScpDriverInterface_v1.1.zip
   If Hoiko already works on this PC, the driver is already installed.
2. A discrete GPU with a Vulkan 1.3 driver is required for pfserve
   (the graphics driver ships the Vulkan loader; no SDK needed).
3. .NET Framework 4.8 (present on Windows 10/11; Hoiko needs it too).
   If the engine fails to start, also install the VC++ x64 redist:
   https://aka.ms/vs/17/release/vc_redist.x64.exe

# Usage
1. Start PPT (Steam). Start a local VS match (offline).
2. Double-click AttaxPpt.exe. A small window opens (the game does not
   have to be running yet — the window waits for it).
3. First time on a new game build, verify the state reading before
   letting it play: press "Probe". It prints the board / next / hold
   it sees in the log; compare with the screen. If they disagree, the
   game update has moved the memory layout and the adapter must not
   play (it would misdrop).
4. Check the settings (player seat 1-4, game PPT/PPT2, speed) and
   press "Start". It plugs in a virtual Xbox 360 controller
   (slot 4 first, then 3/2/1 — same as Hoiko) and plays that seat.
   The log prints [pad] lines with the result of every plug-in
   attempt, including the driver's error code when one is refused.
   Each fresh plug is verified with a test report before it is
   used. If all four slots refuse, it clears possibly stale plugs
   left behind by earlier runs (see below) and retries once. The
   status line shows the engine's GPU once it is running.
5. Menus are NOT automated. The bot plays matches only; it never
   drives the game's menus. At the character select screen use the
   "Pad" panel in the AttaxPpt window: move with the D-pad buttons
   and press A to confirm the character. Once the match starts, the
   bot takes over from the first piece. The pad panel stays live
   between matches too (rematch / character change), and its input
   goes through the same controller the bot plays on.
6. Stop with the "Stop" button (or close the window); the controller
   is unplugged automatically. Settings are saved to attax-ppt.ini
   when you press Start.

Leftovers: if an earlier run was killed or crashed, its controller
can stay plugged in and block a slot — and a controller plugged in
behind leftovers may not land in the game's controller order, so
the game can ignore it. If plugging in keeps failing or the game
ignores the pad, press "Clean up leftover controllers" once BEFORE
starting Hoiko or this app: it unplugs every virtual controller on
the bus, including ones other apps made, so start those apps again
afterwards.

Console mode: run AttaxPpt.exe with any flag (e.g. --probe,
--dry-run, --player 2) and it runs in the console instead of opening
the window; stop it with Ctrl+C. Flags are listed under
attax-ppt.ini below.

# attax-ppt.ini
 player=1          seat to play (1-4)
 game=ppt          ppt or ppt2
 speed=25          input speed (Hoiko semantics: higher is faster)
 viewnext=12       how many next pieces the engine may see
 profile=guideline engine rules profile for PPT
 gpu=              optional GPU name substring if the wrong GPU is picked
 padslot=          written by the app itself: the bus slot it used
                   last run. If that slot is blocked by its own
                   leftover, the app unplugs and reclaims just it.

Command line flags override the ini file; run AttaxPpt.exe with
--dry-run to log pad reports without a real controller, and --turns N
to stop after N pieces.

# If the controller will not plug in
Plugged controllers are state of the SCP Virtual Bus driver, not of
the program that plugged them: a plug left behind by a crashed or
killed run survives and makes its slot refuse every later plug-in
(Windows error 87) until it is unplugged or the PC reboots.
AttaxPpt unplugs its controller on every exit path. At connect time
it also cleans up after itself automatically: the slot it used
last run is unplugged and reclaimed if it is blocked by its own
leftover, a slot that accepts a plug-in but refuses reports is
unplugged and skipped, and if every slot refuses, all four slots
are cleared and the plug-in is retried once. It never unplugs
another app's controller on its own — for a full reset, press the
"Clean up leftover controllers" button (see Usage); that one
removes every virtual controller, including Hoiko's. Each step is
in the [pad] lines of the log. If it still fails, copy those [pad]
lines — they carry the per-slot results and the Windows error
codes that say why the driver refused — and a reboot also clears
stale plugs.

# Notes
- The engine acceptance check: with a decisions.bin corpus next to it,
    pfserve.exe bench pfl_r15_serve.spv tables.bin decisions.bin
  verifies the GPU computes the reference decisions on this machine.
  (The corpus is not included in this package.)
- Multiple instances: copy the folder, like Hoiko.

# Verification status (read this)
- AttaxPpt.exe: the state-reading / planning / input pipeline is
  covered by offline end-to-end tests (memory snapshot -> decision ->
  controller input, with read-back verification). The GUI has been
  run on Windows by the first user (2026-11-25); the manual pad
  panel added in v0.1.1 is compile-checked and its input path is
  covered by the offline tests, but the panel itself has not been
  clicked through on Windows yet.
- pfserve.exe: built from the attax repo (persistent/pfserve.c) with
  MinGW on a Windows build machine (GitHub Actions, 2026-11-25). In
  the first real-machine run (2026-11-25, RTX 4070 SUPER) it started
  on the real GPU, reported "brain ready", and the adapter read the
  live board — the GPU startup path is confirmed. It has NOT yet
  played a full live match: v0.1 stopped at character select (the
  bot confirmed nothing in menus), which v0.1.1 fixes with the
  manual pad panel above. The engine's GPU decisions are still
  unverified until the bench acceptance above has been run with a
  corpus — use Probe first.
- Controller plug-in: on the first user's machine (RTX 4070
  SUPER) the SCP plug-in succeeded in the very first run and then
  failed from the next runs on — with Hoiko and everything else
  closed, so it is not a conflict with Hoiko. The v0.1.2
  diagnostics (per-slot results with Windows error codes) showed
  why: the runs consumed the bus one slot at a time. One run took
  slot 4; the next was refused on slot 4 with error 87 and took
  slot 3; the next was refused on 4 and 3 and took slot 2; in the
  latest run 4, 3 and 2 all refused with error 87 and slot 1
  finally plugged — the earlier builds were not unplugging on
  exit, so each run left one ghost controller behind. In that
  latest run the game also did not accept the pad for the Player
  2 seat (the pad panel's A button would not confirm the
  character): leftovers can disturb the game's controller order
  too, not just block slots. v0.1.3 is the fix: the unplug on
  exit is guaranteed on every path (Stop, closing the window,
  the session ending, the process exiting), the app records its
  slot and reclaims it if its own leftover blocks it, every
  fresh plug is verified with a test report, and the "Clean up
  leftover controllers" button resets the whole bus by hand.
  The exit-path guarantee is covered by the offline tests; the
  reclaim and the cleanup button have not fired on a real
  machine yet. A ViGEmBus backend is planned as a fallback but
  is NOT in this build.
- The memory layout is Hoiko v0-beta1's. A game update can move it;
  that is what Probe is for.
- v0.1.4 (stop-after-a-few-pieces fix): in v0.1.3 the bot could
  stop a few pieces into a match. The executor counted its input
  steps from the spawn position, so a piece whose target sat at
  the left wall (anchor x=-1) could never be confirmed and burned
  all its retries; giving up then left the piece undropped, which
  broke the following pieces' confirmations too; and a garbled
  engine timing value could end the session without a trace in
  the log. v0.1.4 drives each piece to its target from its live
  position, drops a given-up piece where it sits instead of
  abandoning it, rejects malformed engine replies and restarts
  the engine instead of dying, and writes the stop reason
  ([session] stopped: ...) plus per-step timeout details
  ([exec] step timeout: ...) to the log, so a stop now says why.
  The between-matches wait also says what it is: "waiting for a
  match" before the first match, "match over — press A to
  rematch" after one. Covered by the offline tests; the
  live-machine check is still outstanding.
- v0.1.5 (silent-hang hardening): on a real machine v0.1.4 once
  stopped mid-match with no stop reason in the log at all. Two
  waits could block forever without logging: the executor's
  frame gate, when the game's frame counter keeps changing
  without ever increasing (its 3-second stall escape only fires
  when the counter is perfectly still), and the engine reply
  read, which had no timeout. The gate now has an absolute
  10-second ceiling: on expiry it logs "[exec] gate deadline
  exceeded" and proceeds. The engine reply read now times out
  after 15 seconds; the engine is restarted once, and if the
  fresh engine also stays silent the session ends with that
  timeout as its recorded stop reason. Covered by the offline
  tests; the live-machine check is still outstanding.
