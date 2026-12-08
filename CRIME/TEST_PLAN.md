# CRIME — Test Plan

Two layers: an automated headless suite (runs the real `crime.cs` against a stub CPH) and a
manual pass in Streamer.bot/OBS.

---

## A. Automated headless suite

```
cd Z:\HERMES\PROJECTS\crime\build\test
dotnet run
```

The suite drives `Execute()` through fake argument dictionaries. It uses a **separate var store
per platform** — the platform-isolation test depends on that, and the old Hold The Line stub
(which aliases YouTube to Twitch) cannot be reused here.

Randomness is a seeded `System.Random` (`CPH.Rng`, seed 12345), so the statistical checks are
reproducible run to run.

### Coverage

| # | Check | What it proves |
| --- | --- | --- |
| 1 | Success path | Payout lands inside the tier's reward range, balance is exact, cooldown is stamped, lifetime earned is tracked, chat reply fires, overlay event is written |
| 2 | Failure path | Fine lands inside the tier's fine range, strike increments, streak resets, arrest counted, chat reply fires |
| 3 | Clamp at zero | A fine larger than the balance floors at 0, never negative |
| 4 | Addicted halves | 5000 rolls per tier: 60% → ~30%, 45% → ~22.5%, 25% → ~12.5% (±2%) |
| 5 | Strikes escalate | 3 failures with a flat 10-point fine produce 12 / 15 / 17 (×1.25, ×1.5, ×1.75), then the counter resets |
| 6 | Rap sheet | 3rd failure sends the "laying low after a rap sheet" line and stamps a ~30 min cooldown instead of 15 |
| 7 | Strike decay | Strikes last stamped 8 days ago read as 0 before the roll; the next failure makes it 1, not 4 |
| 8 | Cooldown gate | Second attempt inside the window is refused with a minutes-left message and moves no points |
| 9 | Tier distribution | 10,000 picks land ~60 / ~30 / ~10 across Petty / Pro / Heist (±3%) |
| 10 | Critical outcomes | 5000 rolls at a 5% crit chance fire ~5% (±1.5%) |
| 11 | `Enabled = false` | Polite disabled message; balance, cooldown and overlay untouched |
| 12 | `FreeGame = true` | Chat and overlay both fire; balance and lifetime stats do not move |
| 13 | Platform isolation | A YouTube crime moves the YouTube balance and stamps YouTube vars; Twitch balance/cooldown/strikes untouched; reply routes to YouTube only |
| 14 | Overlay lifecycle | State is `active` on resolve with a non-zero event id, a voluminous 56-column ASCII card, banner and ticker; after the hold duration `active` flips to false |
| 15 | Atomic write stress | 250 writes while a reader hammers the state file: zero torn reads |

### Expected result

```
=== N passed, 0 failed ===
```

Exit code is 0 on success, 1 on any failure.

### Re-running after a code change

```
cd Z:\HERMES\PROJECTS\crime
python build/assemble.py     # re-injects : CPHInlineBase into the stub copies
cd build/test && dotnet run
```

`assemble.py` is required because the deliverable declares a bare `public class CPHInline`
(Streamer.bot injects the base class itself); the stub copies need it spelled out so static
access to the instance `CPH` property fails with CS0120 exactly as it does in the real compiler.

---

## B. Compile check

```
cd Z:\HERMES\PROJECTS\crime\build\compile
dotnet build
```

Targets **net48** and references the real `C:\Streamer.bot\Newtonsoft.Json.dll`. The stub's CPH
surface was dumped from `C:\Streamer.bot\Streamer.bot.Plugin.Interface.dll` (v0.2.4) with
Mono.Cecil — it is not guessed.

---

## C. Manual pass in Streamer.bot

Do this after the automated suite is green.

1. **First run installs the assets.** Type `!crime` once. Confirm four files appear in
   `C:\Streamer.bot\Chat Games\Crime\Overlay\`: `crime_overlay.html`, `crime_state.json`,
   `flavor.json`, `leaderboard.json`.
2. **Success and arrest cards.** Run `!crime` until you see both a clean getaway and a bust.
   Confirm the card slides in, holds ~8 s, and the screen returns to empty.
3. **Strikes pips.** Get caught three times in a row (clear `crm_cooldown` between attempts, or
   set `CooldownMinutes = 0`). Confirm the pips go ●○○ → ●●○ → ●●●, then reset.
4. **Streak marker.** Succeed three times in a row. Confirm the `HOT STREAK x3` marker appears.
5. **Most-wanted ticker.** With at least two chatters having played, confirm the ticker rotates
   through the top 3 during the hold.
6. **Critical.** Set `CritSuccessChance = 1.0` temporarily and confirm the CRITICAL card and
   1.5× payout. Set it back to `0.05`.
7. **DREAMGLASS layers.** Confirm the aqua sky-wash and the drifting bokeh orbs sit behind the
   card, the poster sits in its own inset panel, the specular top-light reads on the card's top
   edge, and the wash is tinted by the outcome (chartreuse for a clean getaway, arrest-red for a
   bust). The sheen sweeps across the card every ~13 s. `?demo=1` shows the
   success → bust → crit reel with no game running, and the first frame fires immediately.
8. **Idle transparency.** With no crime on screen, the canvas should be fully transparent —
   no wash, no orbs, no sheen.
9. **FreeGame.** `FreeGame = true` → messages and overlay fire, balance does not move.
10. **Disabled.** `Enabled = false` → polite message, nothing else.
11. **Ambient kill switch.** Set `OverlayAnimationsEnabled = false` → the wash, orbs and sheen
   all disappear and the card stays. Set it back to `true`.
12. **Palette echo.** Change `OverlayBorderColor` in the settings → the derived aqua wash and the
   card border must follow it. (This is the regression test for the `!important` cascade bug —
   see §D.)

---

## D. Browser render pass

Served over a local HTTP server (`python3 -m http.server 8792 --bind 127.0.0.1` in
`build\browser`) and driven in real Chromium at both 1920×1080 and 480×270. Fixtures are
generated by `build\make_browser_fixtures.py` from the overlay embedded in `crime.cs`, so the
shipped file is what gets measured.

| Assertion | Result |
| --- | --- |
| ASCII fill — poster width vs card inner width | **0.939** (≥ 0.85 required) |
| ASCII fill — poster width vs its own content box | **1.000** |
| Banner fill | **1.000** |
| Horizontal clipping, 1920×1080, worst-case content | **0 px** |
| Vertical clipping, 1920×1080, worst-case content | **0 px** |
| Horizontal clipping, 480×270, worst-case content | **0 px** |
| Vertical clipping, 480×270, worst-case content | **0 px** |
| Card fits the stage | right edge at 660 / 1920; stage `scale(1)` at 1920×1080 and `scale(0.25)` at 480×270 |
| Idle transparency | card `""`, `#wash` `opacity 0 / hidden`, all four orbs `0 / hidden` |
| Auto-hide | card visible at 1.2 s, hidden at 4.2 s, **state-file hash unchanged** |
| Ticker / poster XSS | `<img onerror>` and `<script>` render literally; `window.__pwned` undefined; zero injected elements |
| `OverlayScale` | consumed by the CSS transform |
| `OverlayFontScale` | consumed by the em cascade |
| Palette echo | a non-default palette changes the derived wash/orb tints |
| Position anchors | left 40, center 650–1270, right 1260–1880 — and the ambient layer tracks all three |

**Readability floor (measured, not eyeballed).** Text luminance 0.849 against the poster
background: **7.25:1** over the bright busy scene and **10.45:1** over the near-black scene —
both clear WCAG AA. The read-glow (`text-shadow: 0 1px 6px rgba(6,10,13,0.85)`) is what keeps
the light monospace legible when the translucent panel sits over bright gameplay.

**Ambient read (measured, not eyeballed).** Over the near-black scene the ambient zone around
the card averages (58,66,64) against a far-zone (13,19,25); over the bright busy scene the
near-card sample is (169,138,131) against a far-zone (77,143,113). The haze is local to the
card — it does not wash the whole canvas.

---

## E. What the suite does not cover

- **Real chat delivery.** The stub records messages; it does not prove Twitch/YouTube accept
  them. Verify in a real stream.
- **OBS rendering.** Verify visually. `?demo=1` is the fastest way to see every card state
  without playing.
- **Streamer.bot's native cooldown UX.** The suite sets the durations but does not exercise
  Streamer.bot's own cooldown-left args.
- **Cross-restart persistence.** The suite runs in one process. Real persistence is
  Streamer.bot's `persisted: true` user vars, which the code uses on every read and write.
