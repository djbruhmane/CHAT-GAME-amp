# CRIME — Troubleshooting

## `!crime` does nothing at all

| Cause | Check |
| --- | --- |
| **`Enabled` is false** | Open `C:\Streamer.bot\Chat Games\Crime\CRM-Settings.json`. `"Enabled": true`. |
| **Command ID mismatch** | The GUID in `crime.cs` must equal the command's real ID. Recreating the command in Streamer.bot changes it. Compare `CrimeCommandId` against the command's ID in Streamer.bot. |
| **On cooldown** | `crm_cooldown` holds a UTC "not before" timestamp. If the user is inside the window they get a "lay low" reply instead of a crime. Clear the var to test. |
| **Blocked user/group** | `BlockedUsers` / `BlockedGroups` in the settings. Blocked users are silently ignored. |
| **Platform disabled** | `TwitchEnabled` / `YouTubeEnabled` / `KickEnabled`. A disabled platform gets the "not enabled on this platform" message. |
| **Streamer.bot native cooldown** | If `GlobalCooldown` or `UserCooldown` in the settings is > 0, Streamer.bot swallows the command before the code runs and only sends the native cooldown message. |
| **Command not wired to the action** | The command's **Actions** tab must reference the `Crime` action. |
| **Compile failed** | The action shows a compile error. Paste the error back and fix before anything else. |

**Fastest isolation:** set `Enabled = true`, `GlobalCooldown = 0`, `UserCooldown = 0`,
`BlockedUsers = ""`, and delete `crm_cooldown` for your user. If it still does nothing, the
command ID is wrong.

## Points not moving

| Cause | Check |
| --- | --- |
| **`FreeGame` is true** | Settings → `"FreeGame": false`. FreeGame runs every message and the overlay but moves nothing. |
| **Wrong points variable** | `LoadCurrencySettings()` resolves `currency_ProductSettings` → `pointsVar`, then `loyaltyPointsVariable`, then `"points"`. Confirm the var name your loyalty system actually uses. |
| **Balance already at 0 and you got caught** | The fine is clamped at zero, so a 0 balance stays 0. That is correct, not a bug. |
| **`ClampBalanceAtZero` is false** | Fines can then drive the balance negative. Check the setting if you expected a floor. |
| **Looking at the wrong platform** | Balances are per-platform. A Twitch crime never shows up in the YouTube balance. |

## The overlay is empty / never appears

| Cause | Check |
| --- | --- |
| **Wrong path in OBS** | `C:\Streamer.bot\Chat Games\Crime\Overlay\crime_overlay.html` — in the **install** folder, not `Z:\HERMES\PROJECTS\crime`. |
| **File was never installed** | Run `!crime` once; the overlay installs on the first execution. Check the folder. |
| **Browser Source is not transparent** | Set **Custom CSS** to `body { background-color: rgba(0,0,0,0); margin: 0; }` or confirm "Shutdown source when not visible" is off. |
| **OBS is caching** | Tick **Refresh cache of current page** in the Browser Source properties. |
| **The card already expired** | The card holds for `OverlayHoldSec` (default 8 s) and then vanishes by design. Run `!crime` and watch. |
| **`?demo=1` works but real crimes don't** | The overlay is fine; the C# is not writing state. Check `crime_state.json` — if it is missing or never updates, the action is erroring. |
| **`crime_state.json` never appears** | Check the Streamer.bot log for `[CRM]` errors. |

## The overlay is stuck on an old crime

The card hides itself on `expiresAtMs` **with no state change required** — the expiry check sits
above the diff gate, and that behaviour has a permanent test (TEST_PLAN.md §D). A stuck card
therefore means the browser is showing a cached frame. Refresh the source.

If `crime_state.json` itself still says `"active": true` long after the hold, the C# has not run
since — `active` is cleared on the next `!crime` execution.

## The ambient layer is missing

| Cause | Check |
| --- | --- |
| **`OverlayAnimationsEnabled = false`** | Set it back to `true`. That is the documented kill switch. |
| **Custom CSS is hiding it** | Remove `#wash, .orb, #sheenwrap { display: none !important; }` from the browser source's Custom CSS. |
| **Stale overlay file** | An install upgraded from v3 keeps its old file until the version marker is seen. Check `crm-overlay-version: 4` is present in `crime_overlay.html`; if not, delete the file and run `!crime` once. |
| **Streamer.bot restarted mid-event** | The wash and orbs are gated on `active`; they vanish with the card. Expected. |

## Behaviour questions

| Symptom | Explanation |
| --- | --- |
| **"lay low" every time** | Cooldown is `CooldownMinutes` (default 15), plus `CaughtCooldownPenaltyMinutes` (default 5) for each active strike, minus `HotStreakCooldownCutMinutes` (default 2) per success past the streak threshold, never below `MinCooldownMinutes` (default 5). A rap sheet doubles the cooldown for that round. |
| **Cooldown seems longer after a bust** | Expected. Each active strike adds `CaughtCooldownPenaltyMinutes`. Strikes decay after `StrikeDecayDays`. |
| **Cooldown seems shorter on a streak** | Expected. A success past the streak threshold cuts `HotStreakCooldownCutMinutes`, down to `MinCooldownMinutes`. |
| **Cooldown message says seconds** | Under 90 seconds left the message switches to seconds by design. |
| **Fine seems too big** | Fines scale with strikes: `base × (1 + 0.25 × strikes)`. Three strikes is 1.75×. Critical failures are a further 1.5×. The fine is never more than the balance. |
| **A random event fired** | `EventChance` (default 0.20) decides whether a crime gets an event. Events live in `Events` and shift the payout or the fine. |
| **Strikes will not go away** | Only time clears them (`StrikeDecayDays`, default 7) or hitting `MaxStrikes`, which resets the counter. Success does **not** clear strikes. |
| **Addicted user has terrible odds** | `AddictedMultiplier` (default 0.5) halves the tier's success rate. A Heist at 25% becomes 12.5%. |
| **Someone is not flagged addicted** | The flag is the legacy `addicted` user var (set elsewhere) **or** the `AddictedUsers` / `AddictedGroups` settings lists. All are OR'd together. |

## Tuning reference

Everything is in `CRM-Settings.json`, re-read on every `!crime` — no recompile needed.

### Crime table

| Key | Default | Meaning |
| --- | --- | --- |
| `CooldownMinutes` | `15` | Base per-user cooldown. Doubled after a rap sheet. |
| `CaughtCooldownPenaltyMinutes` | `5` | Extra minutes for each active strike. |
| `HotStreakCooldownCutMinutes` | `2` | Minutes cut per success past the streak threshold. |
| `MinCooldownMinutes` | `5` | Floor for the dynamic cooldown. |
| `EventChance` | `0.20` | Chance a random event fires on a crime. |
| `AddictedMultiplier` | `0.5` | Success-rate multiplier for addicted users. |
| `MaxStrikes` | `3` | Failures before the rap-sheet penalty. `0` disables. |
| `StrikeFineMultiplier` | `0.25` | Fine × (1 + this × strikes). |
| `StrikeDecayDays` | `7` | Clean days before strikes reset. |
| `ClampBalanceAtZero` | `true` | Floor the balance at 0. |
| `CritSuccessChance` | `0.05` | Chance of a 1.5× payout. |
| `CritFailChance` | `0.05` | Chance of a 1.5× fine. |
| `CritMultiplier` | `1.5` | Critical multiplier. |
| `StreakAnnounceThreshold` | `3` | Consecutive successes before the hot-streak line. |

### Tiers

Each entry in `Tiers` is a weighted bucket. The tier is picked by weight, then a crime is picked
uniformly from that tier.

| Tier | Weight | Reward | Fine | Success |
| --- | --- | --- | --- | --- |
| Petty | 60 | 10–25 | 5–15 | 60% |
| Pro | 30 | 25–60 | 20–40 | 45% |
| Heist | 10 | 80–200 | 50–100 | 25% |

**Expected value per `!crime` at base rates, before strikes and crits:**

- Petty: `0.60 × 17.5 − 0.40 × 10 = +6.5`
- Pro: `0.45 × 42.5 − 0.55 × 30 = +2.6`
- Heist: `0.25 × 140 − 0.75 × 75 = −18.25`

Weighted: `0.6 × 6.5 + 0.3 × 2.6 + 0.1 × (−18.25) = +2.86` per crime.

**That is a net faucet.** Over a 15-minute cooldown the theoretical ceiling is ~+11 points per
user per hour, before crits (which add a little) and before the strike multiplier (which takes
more). If that is too generous, the cheapest levers are: lower `RewardMax`, raise `FineMin`, or
lower `SuccessRate`. `MaxStrikes` and `StrikeFineMultiplier` are the sink that punishes repeat
failures.

### Overlay

| Key | Default | Meaning |
| --- | --- | --- |
| `OverlayFolder` | `Overlay` | Sub-folder under `Chat Games\Crime`. |
| `OverlayScale` | `1.0` | Card scale (consumed by the CSS transform). |
| `OverlayFontScale` | `1.0` | Card font scale (cascades in em). |
| `OverlayHoldSec` | `8` | How long the card stays up. |
| `OverlayAnimationsEnabled` | `true` | Hides the whole ambient layer when false. |
| `OverlayTextColor` | `#E9EEF3` | Primary copy. Also derives the glass hairlines and the read-glow. |
| `OverlayPanelColor` | `#0C1116` | Smoked charcoal base, drawn at 52–72% alpha over layered gradients. |
| `OverlayBorderColor` | `#2BA61E` | Channel green — card border on a success, pips, rules. |
| `OverlaySuccessColor` | `#CCCD25` | Chartreuse — clean getaway, hot streak, success tint. |
| `OverlayDangerColor` | `#E0503C` | Arrest red-orange — bust border, worst-case, bust tint. |
| `OverlayAccentColor` | *(empty)* | The aqua accent. Empty = derived from `OverlayBorderColor` (lifted toward white, blended toward the text colour, then cooled toward the sky). Set it to pin the wash by hand. |

**No backdrop blur, on purpose.** An OBS browser source only ever sees its own page, so
`backdrop-filter: blur()` would blur nothing but the page's own background. The dreamy read comes
from in-page layers: a sky wash (`#wash`), four heavily-blurred bokeh orbs, an inner aqua glow
(`inset 0 0 46px var(--card-glow)`) and a 13 s sheen sweep clipped to the card by `#sheenwrap`.

**If the dark-scene read is weak.** The wash alphas are computed from the palette at runtime.
Raise them with Custom CSS rather than picking lighter palette hexes, which would wash the text
out:

```
#wash { opacity: 0.55 !important; }
.orb { opacity: 0.9 !important; }
#card { --card-glow: rgba(152,214,227,0.22) !important; }
```

Measured on a near-black scene with the defaults, the ambient zone around the card averages about
(58,66,64) against a far-zone (13,19,25) — the haze is clearly present. If you want more, those
three knobs are the lever.

**Killing the ambient layer entirely.** Set `OverlayAnimationsEnabled = false`, or paste the
documented Custom CSS: `#wash, .orb, #sheenwrap { display: none !important; }`.

### Chat templates

`MsgSuccess`, `MsgFail`, `MsgCritSuccess`, `MsgCritFail`, `MsgStreak`, `MsgMaxStrikes`,
`MsgCooldown`, `MsgDisabled`, `MsgPlatformDisabled`, `GlobalCooldownMsg`, `UserCooldownMsg`.

Tokens: `{user}` `{crime}` `{amount}` `{balance}` `{strikes}` `{streak}` `{tier}` `{points}`.
The two cooldown templates use `{0}` / `{1}` because they go through `string.Format`.

---

## Logs

Streamer.bot log lines are prefixed `[CRM]`. The daily action log is at
`C:\Streamer.bot\Chat Games\Logs\CRM-log-YYYY-MM-dd.txt` when `LogToFile` is true.

Each line records result, platform, user, crime, amount, strikes and streak — enough to
reconstruct any economy question without touching the database.
