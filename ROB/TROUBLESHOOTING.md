# ROB — Troubleshooting

## `!rob @somebody` says "I can't see them"

This is the expected reply when a name cannot be resolved. It is **not** a bug, and it is the one
behaviour most likely to confuse people because the old game only ever worked on Twitch.

| Cause | Check |
| --- | --- |
| **YouTube or Kick, typed name** | There is no by-name user lookup for those platforms in Streamer.bot. Only Twitch has one. A typed YouTube or Kick name can only resolve if Streamer.bot populated `targetUserId`. Add an **Add Target Info** action (see WIRING.md). |
| **The target has never chatted** | Twitch's lookup finds anybody on Twitch. YouTube/Kick need Streamer.bot to know the person, so have them chat once. |
| **Typo / wrong case** | The lookup is case-insensitive on login, but a typo is a typo. |
| **`targetUserName` populated without `targetUserId` on YouTube/Kick** | Without a by-name lookup there is nothing to resolve the name to. Wire an **Add Target Info** action into the command so `targetUserId` is populated. |
| **No target at all** | You get the usage line instead: `who are you trying to rob? Usage: !rob @username`. |
| **Target is the channel's bot or broadcaster** | Those accounts are never valid victims. You get the "off limits" line. |

**How to make YouTube/Kick work:** add an **Add Target Info** action to the `!rob` command's action
list, above the Execute Code sub-action. Streamer.bot's variable list then exposes
`%targetUser%`, `%targetUserName%`, `%targetUserId%` and `%targetUserProfileImageUrl%`, and the
code picks up `targetUserId` directly.

**Full resolution order** (for reference): `targetUserId` → `targetUserName` / `targetUser` →
`input0` → the first token after the command in the chat message.

---

## `!rob` says "they're beyond your reach — different turf"

Also expected. A robber may only target users on their own platform — it is a locked policy, not a
setting.

Triggered when:

- `targetPlatform` names a platform other than the robber's, or
- a typed name resolves on Twitch while the robber is on YouTube or Kick (the Twitch lookup is
  probed so the failure reads as "different turf" instead of a confusing "can't see them").

No points move, no vars are written, and no overlay event fires. Both ledgers stay exactly as they
were. There is no house funding and no fractional cross-platform loot — a Twitch balance and a
YouTube balance never touch.

If you expected the target to be on your platform, check which platform the name actually belongs
to. A YouTube robber typing a Twitch username will always get this line.

---

## `!rob` says the target "is still under protection"

Expected. After a successful heist the victim is unrobbable for `VictimShieldMinutes` (default 60).
The attempt is refused with the protection line and consumes **nothing** — no roll, no cooldown, no
points. Pick someone else.

---

## Points not moving

| Cause | Check |
| --- | --- |
| **`FreeGame` is true** | Settings → `"FreeGame": false`. FreeGame runs every message and the overlay but moves nothing. |
| **Wrong points variable** | `LoadCurrencySettings()` resolves `currency_ProductSettings` → `pointsVar`, then `loyaltyPointsVariable`, then `"points"`. Confirm the var name your loyalty system actually uses. |
| **The target is shielded** | See above. No points move and no cooldown is consumed. |
| **The pair is on cooldown** | The same robber cannot hit the same victim within `PairCooldownMinutes` (default 120). No points move and no cooldown is consumed. |
| **You got busted** | A bust moves points **out of your balance**; the victim's balance is untouched. The fine is not credited to anyone. |
| **Balance already at 0 and you got caught** | The fine is clamped at zero, so a 0 balance stays 0. That is correct, not a bug. |
| **`ClampBalanceAtZero` is false** | Fines can then drive the balance negative. Check the setting if you expected a floor. |
| **Looking at the wrong platform** | Balances are per-platform. A Twitch rob never shows up in the YouTube balance. |
| **Cross-platform attempt** | "Different turf" moves nothing by design. |

---

## `!rob` does nothing at all

| Cause | Check |
| --- | --- |
| **`Enabled` is false** | Open `C:\Streamer.bot\Chat Games\Rob\ROB-Settings.json`. `"Enabled": true`. |
| **Command ID mismatch** | The GUID in `rob.cs` must equal the command's real ID. Recreating the command in Streamer.bot changes it. Compare `RobCommandId` against the command's ID. |
| **On cooldown** | `rob_cooldown` (success) or `rob_jail_until` (bust) holds a UTC "not before" timestamp. If the user is inside the window they get the lay-low / slammer reply instead of a heist. Clear the var to test. |
| **Blocked user/group** | `BlockedUsers` / `BlockedGroups` in the settings. Blocked users are silently ignored. |
| **Platform disabled** | `TwitchEnabled` / `YouTubeEnabled` / `KickEnabled`. A disabled platform gets the "not enabled on this platform" message. |
| **Streamer.bot native cooldown** | If `GlobalCooldown` or `UserCooldown` in the settings is > 0, Streamer.bot swallows the command before the code runs and only sends the native cooldown message. |
| **Command not wired to the action** | The command's **Actions** tab must reference the `Rob` action. |
| **Compile failed** | The action shows a compile error. Paste the error back and fix before anything else. |

**Fastest isolation:** set `Enabled = true`, `GlobalCooldown = 0`, `UserCooldown = 0`,
`BlockedUsers = ""`, and delete `rob_cooldown` / `rob_jail_until` for your user. If it still does
nothing, the command ID is wrong.

---

## The overlay is empty / never appears

| Cause | Check |
| --- | --- |
| **Wrong path in OBS** | `C:\Streamer.bot\Chat Games\Rob\Overlay\rob_overlay.html` — in the **install** folder, not `Z:\HERMES\PROJECTS\rob`. |
| **File was never installed** | Run `!rob` once; the overlay installs on the first execution. Check the folder. |
| **Browser Source is not transparent** | Set **Custom CSS** to `body { background-color: rgba(0,0,0,0); margin: 0; }` or confirm "Shutdown source when not visible" is off. |
| **OBS is caching** | Tick **Refresh cache of current page** in the Browser Source properties. |
| **The card already expired** | The card holds for `OverlayHoldSec` (default 8 s) and then vanishes by design. Run `!rob` and watch. |
| **`?demo=1` works but real heists don't** | The overlay is fine; the C# is not writing state. Check `rob_state.json` — if it is missing or never updates, the action is erroring. |
| **`rob_state.json` never appears** | Check the Streamer.bot log for `[ROB]` errors. |

---

## The overlay is stuck on an old heist

The card hides itself on `expiresAtMs` with **no state change required** — that is the crime v2
lesson and it has a permanent test (see `TEST_PLAN.md` §D). A stuck card therefore means the
browser is showing a cached frame. Refresh the source.

If `rob_state.json` itself still says `"active": true` long after the hold, the C# has not run
since — `active` is cleared on the next `!rob` execution.

---

## Behaviour questions

| Symptom | Explanation |
| --- | --- |
| **"lay low" every time** | `rob_cooldown` — 30 min after a success. |
| **"in the slammer" every time** | `rob_jail_until` — 45 min after a bust, doubled to ~90 at max heat, ×1.5 on a crit fail. |
| **Cooldown message says seconds** | Under 90 seconds left the message switches to seconds by design. |
| **The take seems small** | The steal is 5–15% of the **victim's** balance, capped at `MaxStealCap` (150). Robbing a poor viewer yields little by design. |
| **The fine seems big** | 20% of **your own** balance, clamped to [25, 250]. Addicted users pay ×1.25. Crit fails pay double. The fine is never more than your balance. |
| **A random twist fired** | `TwistChance` (default 0.25) decides whether an attempt gets a twist. A twist scales only the take (success) or the fine (fail), and its text appears in chat and on the card. |
| **RED HOT gives more but hurts more** | At heat 5/5 the take is ×1.5 (still capped) and a bust is a ~90 min slammer. Intentional risk curve. |
| **Heat will not go away** | Heat only decays with **idle time** — one level per `HeatDecayHours` (default 1). A bust resets it to 0 immediately, but the `rob_heat_time` timestamp is deliberately **not** touched, so the old game's "heat silently decayed during jail" bug cannot come back. |
| **Addicted user has terrible odds** | Addicted users get a flat 18% base rate (not a multiplier), then the heat penalty is subtracted, then the 5% floor applies. At heat 5 that is 18 − 25 → floored to 5%. |
| **Someone is not flagged addicted** | The flag is the legacy `addicted` user var (set elsewhere) **or** the `AddictedUsers` / `AddictedGroups` settings lists. All are OR'd together. |
| **Revenge did not trigger** | The victim's `rob_last_robbed_by` must name you and be inside `RevengeWindowHours` (default 24). It is written on a successful heist only. |

---

## Tuning reference

Everything is in `ROB-Settings.json`, re-read on every `!rob` — no recompile needed.

### Economy

| Key | Default | Meaning |
| --- | --- | --- |
| `MinRobberBalance` | `30` | Skin in the game. |
| `MinTargetBalance` | `20` | Can't rob the destitute. |
| `StealPercentMin` / `StealPercentMax` | `5` / `15` | Percent of the **victim's** balance. |
| `MaxStealCap` | `150` | Hard cap per heist (crits cap at 2×). |
| `MinSteal` | `1` | Minimum take. |
| `FinePercent` | `20` | Percent of the **robber's own** balance. |
| `FineMin` / `FineMax` | `25` / `250` | Fine clamps. |
| `AddictedFineMultiplier` | `1.25` | Addict fine multiplier. |
| `ClampBalanceAtZero` | `true` | Floor the balance at 0. |

### Odds

| Key | Default | Meaning |
| --- | --- | --- |
| `BaseSuccessRate` | `30` | Carried over from the old game. |
| `AddictedBaseRate` | `18` | Flat replacement, then heat is subtracted, then the 5% floor. |
| `HeatPenaltyPerLevel` | `5` | Success-rate points lost per heat level. |
| `MinSuccessRate` | `5` | Success-rate floor. |
| `MaxHeat` | `5` | Heat cap. |
| `HeatDecayHours` | `1` | One heat level per this many idle hours. |
| `RevengeSuccessBonus` | `10` | Percent added when robbing back someone who robbed you. |
| `RevengeWindowHours` | `24` | Revenge window. |

### Depth

| Key | Default | Meaning |
| --- | --- | --- |
| `VictimShieldMinutes` | `60` | Victim is unrobbable after being robbed. |
| `PairCooldownMinutes` | `120` | Same robber cannot hit the same victim twice inside this. |
| `RedHotStealMultiplier` | `1.5` | Take bonus at max heat (still capped). |
| `RedHotJailMultiplier` | `2.0` | Jail multiplier at max heat. |
| `CritSuccessChance` / `CritFailChance` | `0.05` / `0.05` | Critical odds. |
| `CritStealMultiplier` | `2.0` | Crit take multiplier (capped at 2× `MaxStealCap`). |
| `CritFineMultiplier` | `2.0` | Crit fine multiplier. |
| `CritJailMultiplier` | `1.5` | Crit jail multiplier. |

### Overlay

| Key | Default | Meaning |
| --- | --- | --- |
| `OverlayFolder` | `Overlay` | Sub-folder under `Chat Games\Rob`. |
| `OverlayScale` | `1.0` | Card scale (consumed by the CSS transform). |
| `OverlayFontScale` | `1.0` | Card font scale (cascades in em). |
| `OverlayHoldSec` | `8` | How long the card stays up. |
| `OverlayAnimationsEnabled` | `true` | Hides the ambient layer (wash, orbs, sheen) when false. |
| `OverlayTextColor` | `#E9EEF3` | Primary copy. Also derives the glass hairlines and specular top-light. |
| `OverlayPanelColor` | `#0C1116` | Smoked charcoal, drawn at 52–72% alpha. |
| `OverlayBorderColor` | `#2BA61E` | Channel green — card border on a success, pips, rules. |
| `OverlaySuccessColor` | `#CCCD25` | Chartreuse — heist border, RED HOT, success ambient tint. |
| `OverlayDangerColor` | `#E0503C` | Bust border and ambient tint. |
| `OverlayAccentColor` | *(empty)* | Aqua accent. Empty = derived from the border hex (lifted toward white, blended toward the text colour, then cooled toward the sky). Set it to pin the accent by hand. |

**There is no backdrop blur.** An OBS browser source only ever sees its own page, so a real
`backdrop-filter` would blur nothing but the page's own background. The dreamy read is built from
in-page gradients, an inner card glow, a specular top-light, drifting bokeh orbs and a sheen sweep,
so it reads the same over any scene. If you want the panel more opaque, raise the alphas in the
`#card` rule (`--panel-hi` / `--panel-lo`) rather than picking a lighter `OverlayPanelColor`,
which would wash the text out.

**If the palette looks stuck on the defaults.** The overlay applies the settings through a
custom-property echo on `:root`, so `--text` must equal `OverlayTextColor` and `--accent` must
equal `OverlayAccentColor` (or the derived aqua when that setting is left empty). If it does not,
an `!important` on the `:root` defaults is the cause — an inline custom property cannot override a
stylesheet `!important`, so the echo is silently ignored. The shipped overlay ships plain
declarations; a hand-edited file that re-adds `!important` will ignore the settings. Check with
`getComputedStyle(document.documentElement).getPropertyValue('--text')` in the console.

### Chat templates

`MsgSuccess`, `MsgFail`, `MsgCritSuccess`, `MsgCritFail`, `MsgRevenge`, `MsgCooldown`, `MsgJail`,
`MsgShielded`, `MsgPairCooldown`, `MsgSelfRob`, `MsgDifferentTurf`, `MsgUnresolved`, `MsgNoTarget`,
`MsgMinRobber`, `MsgMinTarget`, `MsgDisabled`, `MsgPlatformDisabled`, `GlobalCooldownMsg`,
`UserCooldownMsg`.

Tokens: `{robber}` `{target}` `{amount}` `{robberBal}` `{targetBal}` `{heat}` `{fine}` `{time}`
`{points}` `{redhot}` `{crit}` `{revenge}` `{rate}` `{bustHeat}` `{addicted}`.
The two cooldown templates use `{0}` / `{1}` because they go through `string.Format`.

---

## Logs

Streamer.bot log lines are prefixed `[ROB]`. The daily action log is at
`C:\Streamer.bot\Chat Games\Logs\ROB-log-YYYY-MM-dd.txt` when `LogToFile` is true.

Each line records result, platform, robber → victim, amount, heat and fine — enough to reconstruct
any economy question without touching the database.
