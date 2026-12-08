# ROB — Test Plan

Three layers: an automated headless suite (runs the real `rob.cs` against a stub CPH), a browser
render pass (real Chromium against the real overlay), and a manual pass in Streamer.bot/OBS.

---

## A. API evidence — the target-resolution decision

The brief required dumping the installed CPH surface before writing any lookup code. Done with
Mono.Cecil against the real assembly.

**How to reproduce**

```
cd Z:\Hermes\hermes\cache\scratch\robapidump
dotnet run -- "IInlineInvokeProxy"          # the whole CPH surface
dotnet run -- "Model.BaseUserInfo"          # the identity fields
```

(The dump program is `robapidump\Program.cs`; it reads
`C:\Streamer.bot\Streamer.bot.Plugin.Interface.dll` and prints every public type's properties and
methods with full signatures.)

**Result — every user-info method in v0.2.4**

```
IInlineInvokeProxy :: TwitchUserInfo      TwitchGetBroadcaster()
IInlineInvokeProxy :: TwitchUserInfo      TwitchGetBot()
IInlineInvokeProxy :: TwitchUserInfo      TwitchGetUserInfoById(string userId)
IInlineInvokeProxy :: TwitchUserInfo      TwitchGetUserInfoByLogin(string userLogin)      <-- the only by-name lookup
IInlineInvokeProxy :: TwitchUserInfoEx    TwitchGetExtendedUserInfoById(string userId)
IInlineInvokeProxy :: TwitchUserInfoEx    TwitchGetExtendedUserInfoByLogin(string userLogin)
IInlineInvokeProxy :: YouTubeUserInfo     YouTubeGetBroadcaster()
IInlineInvokeProxy :: YouTubeUserInfo     YouTubeGetBot()
IInlineInvokeProxy :: TrovoUserInfo       TrovoGetBroadcaster()
IInlineInvokeProxy :: TrovoUserInfo       TrovoGetBot()
IInlineInvokeProxy :: KickUserInfo        KickGetBroadcaster()
IInlineInvokeProxy :: KickUserInfo        KickGetBot()
```

**Chosen call**

```csharp
CPH.TwitchGetUserInfoByLogin(name)   // -> Streamer.bot.Plugin.Interface.Model.TwitchUserInfo
```

`TwitchUserInfo : BaseUserInfo`, and `BaseUserInfo` carries:

```
PROP System.String UserName
PROP System.String UserLogin
PROP System.String UserId
PROP System.DateTime LastActive
PROP System.DateTime PreviousActive
```

`UserId` is the stable identity used for every var read and write.

**Conclusion.** YouTube, Kick and Trovo expose **no** by-name user lookup in v0.2.4 — only
broadcaster and bot lookups. There is no `YouTubeGetUserInfoByLogin`, no `KickGetUserInfoByLogin`,
and no generic `GetUserInfoByName`. The fallback path in `WIRING.md` §1 is therefore mandatory on
those platforms, and the cross-platform probe (a Twitch lookup attempted for a non-Twitch robber)
is what makes "different turf" reachable at all.

The compiled stub in `build\compile\Stub.cs` is generated from this dump, not from memory. It is
why `LookupByName` had to become an instance method: the stub models `CPH` as an instance
property, so a static helper touching it fails with **CS0120** exactly as it does in the real
Streamer.bot compiler.

---

## B. Automated headless suite

```
cd Z:\HERMES\PROJECTS\rob\build\test
dotnet run
```

The suite drives `Execute()` through fake argument dictionaries. It uses a **separate var store per
platform** — the platform-isolation and cross-platform tests depend on that.

Randomness is a seeded `System.Random` (`CPH.Rng`, seed 12345), so the statistical checks are
reproducible run to run. Tests that need a guaranteed outcome use the `ForceSuccess` / `ForceFail`
helpers rather than hoping the dice cooperate.

### Coverage

| # | Check | What it proves |
| --- | --- | --- |
| 1 | Success path + conservation | Steal lands in 5–15% of the victim's balance, both balances exact, gain === loss, cooldown stamped, heat +1, stats tracked, chat + overlay fire |
| 2 | Conservation invariant | 25 consecutive heists: every gain equals the victim's loss, the victim never goes negative, and the ledger total is unchanged |
| 3 | Bust conservation | A bust leaves the victim's balance untouched; the fine is never credited to the victim |
| 4 | Steal percent band | 10,000 heists: min 5.00%, max 15.00%, mean 10.02% |
| 5 | Steal cap and minimum | Amount never exceeds `MaxStealCap`; minimum steal is 1; a victim with 1 point ends at exactly 0 |
| 6 | Fine band + clamps | 20% of the robber's balance, clamped to [25, 250] at both ends |
| 7 | Addicted fine ×1.25 | 200 → 250 |
| 8 | Critical outcomes | Crit success doubles the take (100 → 200, cap 2×150); crit fail doubles the fine (200 → 400) and multiplies jail ×1.5 (45 → ~68 min) |
| 9 | Heat decay | Heat 5 with 2.5 idle hours → 3, then +1 for the success = 4 |
| 10 | Heat timestamp on a bust | Failure resets heat to 0 and leaves `rob_heat_time` **byte-identical** — regression test for old bug 4 |
| 11 | Success floor | `BaseSuccessRate` 20 with heat 5 → floored at 5%; observed 4.62% over 5,000 rolls |
| 12 | RED HOT | Heat 5: steal ×1.5 (100 → 150, still capped), jail ×2 (45 → ~90 min), RED HOT on chat and overlay |
| 13 | Victim shield | Distinct message, no points moved, **no cooldown consumed** |
| 14 | Per-pair cooldown | Distinct message, no points moved, no robber cooldown consumed |
| 15 | Revenge window | Inside 24 h → REVENGE banner on chat and overlay; after 24 h → normal |
| 16 | Jail vs cooldown | Success stamps ~30 min ("lay low"), a bust stamps ~45 min in `rob_jail_until` ("slammer"), and the lay-low var stays 0 |
| 17 | Cross-platform policy | YouTube robber + Twitch name → turf message, zero points moved, **zero `rob_*` vars written on either platform**, no overlay event. `targetPlatform` declares the same |
| 18 | Target resolution | `targetUserId`, `@name` from the message, the old game's `user` + `input0` args, unknown name → "can't see them", missing target → usage |
| 19 | Self-rob | Distinct message, no points moved |
| 20 | Minimum balances | Robber below 30 refused; victim below 20 refused |
| 21 | `Enabled = false` | Polite message; balance, cooldown and overlay untouched |
| 22 | `FreeGame = true` | Chat and overlay fire; neither balance moves; lifetime earned not tracked |
| 23 | Platform isolation | A YouTube rob moves the YouTube balance and stamps YouTube vars; Twitch untouched; reply routed to YouTube only |
| 24 | Blocked user | Silently ignored |
| 25 | Leaderboard | Top entry is the robber, earned matches the var, the victim's entry carries its loss, ticker populated |
| 26 | Overlay lifecycle | Active on resolve with a non-zero event id, ASCII vault card, banner, ticker, `maxHeat`/shield/revenge-window carried; `active` flips false after the hold |
| 27 | Overlay auto-hide | The inactive state is byte-stable across writes |
| 28 | Atomic write stress | 250 writes while a reader hammers the file: 4,127 reads, **zero torn reads** |
| 29 | Self-install | All four assets created, version marker present, Clear Glass palette present, polls `rob_state.json`, no `.innerHTML`, accepts XHR status 0 and 200 |

### Expected result

```
=== 133 passed, 0 failed ===
```

Exit code is 0 on success, 1 on any failure.

### Re-running after a code change

```
cd Z:\HERMES\PROJECTS\rob
python build/assemble.py      # re-inject : CPHInlineBase into the stub copies
cd build/test && dotnet run
```

`assemble.py` is required because the deliverable declares a bare `public class CPHInline`
(Streamer.bot injects the base class itself); the stub copies need it spelled out so static access
to the instance `CPH` property fails with CS0120 exactly as it does in the real compiler.

---

## C. Compile check

```
cd Z:\HERMES\PROJECTS\rob\build\compile
dotnet build
```

Targets **net48** and references the real `C:\Streamer.bot\Newtonsoft.Json.dll`.

```
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

The stub's CPH surface was dumped from `C:\Streamer.bot\Streamer.bot.Plugin.Interface.dll`
(v0.2.4) with Mono.Cecil — it is not guessed. Two real bugs were caught this way before the suite
ever ran: an unqualified `TwitchUserInfo` (CS0246) and a static helper touching the instance
`CPH` property (CS0120).

---

## D. The auto-hide test (permanent entry)

This is the crime v2 lesson, kept as a permanent entry because it is the one overlay bug that
silently ships.

**The failure mode:** `poll()` compares the raw response text against the last render and returns
early when nothing changed. A card whose hold has elapsed therefore stays on screen forever if the
C# has not rewritten the state file — which is exactly what happens when Streamer.bot is busy or
the command does not fire again.

**The fix:** the expiry/inactive check sits **above** the diff gate.

```js
if (!st || !st.active || Date.now() >= st.expiresAtMs) {
  lastText = null;   // a later active state with identical bytes must still render
  hide();
  return;
}
if (xhr.responseText === lastText) return;
```

**The test** (browser pass, real Chromium, real file):

1. Write an active state with `expiresAtMs = now + 2500`.
2. Load `rob_overlay.html` and confirm the card is visible.
3. Hash `rob_state.json`.
4. Wait 3 s — past expiry — **without touching the file**.
5. Confirm the card is hidden and the hash is unchanged.

**Observed**

```
AUTO-HIDE
  class at 1.2s : 'on success'
  class at 4.2s : ''
  state hash unchanged: True
  hash: 64e8f7db012a330a -> 64e8f7db012a330a
```

The card hides itself with **no state change at all**. The headless suite covers the companion
invariant: two consecutive inactive writes are byte-identical.

---

## E. Browser render pass

Served over a local HTTP server (`python3 -m http.server 8791` in `build\browser`) and driven in
real Chromium. Fixtures are generated by `build\make_browser_fixtures.py` from the overlay
embedded in `rob.cs` — the embedded copy and the template are byte-identical
(md5 `20d8ee08ee56eb583a2e1ef2e4b3529c`).

| State | Observed |
| --- | --- |
| Demo reel | Card renders; `cls="on success"`, `CLEAN GETAWAY`, ticker rotating |
| Success at heat 2 | `cls="on success"`, `TAKE +42 / ROBBER 1204 / VICTIM 78 / HEAT ●●○○○ / LAY LOW 30 MIN`, border `rgb(204,205,37)` = `#CCCD25` |
| Bust | `cls="on fail"`, `BUSTED`, `FINE -240 / ROBBER 964 / VICTIM 120 / HEAT ○○○○○ / SLAMMER 45 MIN`, border `rgb(224,80,60)` = `#E0503C` |
| Crit revenge at RED HOT | `cls="on success crit"`, `CRITICAL SCORE`, badges `RED HOT` + `REVENGE`, `HEAT ●●●●● RED HOT` |
| Idle | `cls=""` — no card, canvas empty |
| `?position=right` | `body.pos-right`, card right edge 40 px from the viewport edge |
| `OverlayScale` | `scale: 1.5` → `transform: matrix(1.5, 0, 0, 1.5, 0, 0)` |
| `OverlayFontScale` | `fontScale: 1.25` → `font-size: 17.5px` (14 px × 1.25) |
| Auto-hide | Card hides with the state file hash unchanged (§D) |
| Ticker XSS | `<img src=x onerror=…>` and `<script>…` render literally; `window.__pwned` and `window.__pwned2` are `undefined`; zero `img`/`script` elements inside `#card` |

The overlay is never served with `innerHTML` — the self-install test asserts the string is absent
from the shipped HTML.

---

## F. Manual pass in Streamer.bot

Do this after the automated suite is green.

1. **First run installs the assets.** Type `!rob @someone` once. Confirm four files appear in
   `C:\Streamer.bot\Chat Games\Rob\Overlay\`: `rob_overlay.html`, `rob_state.json`, `flavor.json`,
   `leaderboard.json`.
2. **Success and bust cards.** Run `!rob @someone` until you see both a clean getaway and a bust.
   Confirm the card slides in, holds ~8 s, and the screen returns to empty.
3. **Heat pips.** Succeed five times in a row (clear `rob_cooldown` between attempts, or set
   `SuccessCooldownMinutes = 0`). Confirm the pips go ●○○○○ → ●●○○○ → … → ●●●●● and the RED HOT
   tag appears at max heat.
4. **RED HOT risk.** At max heat, confirm the take is larger and a bust sends the robber to the
   slammer for ~90 min instead of 45.
5. **Victim shield.** Rob the same person twice in a row. The second attempt should be refused
   with the protection line and should **not** start a cooldown.
6. **Revenge.** Have the victim rob you, then rob them back within 24 h. Confirm the REVENGE
   banner and the +10% odds.
7. **Most-wanted ticker.** With at least two chatters having played, confirm the ticker rotates
   through the top 3 during the hold.
8. **Critical.** Set `CritSuccessChance = 1.0` temporarily and confirm the CRITICAL card and the
   doubled take. Set it back to `0.05`.
9. **Glass layers.** Confirm the panel is translucent over the game, the poster sits in its own
   inset panel, and the bloom behind the card is tinted by the outcome. `?demo=1` shows the reel
   with no game running.
10. **Idle transparency.** With no heist on screen, the canvas should be fully transparent.
11. **Cross-platform.** Rob a name that only exists on Twitch from a YouTube command. Confirm the
    "different turf" line and that neither balance moved.
12. **FreeGame.** `FreeGame = true` → messages and overlay fire, balances do not move.
13. **Disabled.** `Enabled = false` → polite message, nothing else.

---

## G. What the suite does not cover

- **Real chat delivery.** The stub records messages; it does not prove Twitch/YouTube accept them.
  Verify in a real stream.
- **OBS rendering.** Verified in Chromium, not in OBS. `?demo=1` is the fastest way to see every
  card state without playing.
- **Streamer.bot's native cooldown UX.** The suite sets the durations but does not exercise
  Streamer.bot's own cooldown-left args.
- **Cross-restart persistence.** The suite runs in one process. Real persistence is
  Streamer.bot's `persisted: true` user vars, which the code uses on every read and write.
- **YouTube/Kick name resolution end to end.** There is no API to test against — that is the
  documented limitation, not a gap in the suite.
