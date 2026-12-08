# ROB — Wiring Guide

One command (`!rob @target`) → one action → one **Execute C# Code** sub-action. No ticker, no
subcommands, no external extensions.

---

## 1. TARGET RESOLUTION — read this first

This is the part that killed the old build, so it goes at the top.

The old `!rob` resolved a chat-typed name through **Tawmae's** `GetUserInfo`, which only ever
worked on Twitch. There is no Tawmae in this build. Resolution is pure CPH API, and the
installed API surface is smaller than you'd expect.

### What actually exists in Streamer.bot v0.2.4

Dumped from `C:\Streamer.bot\Streamer.bot.Plugin.Interface.dll` with Mono.Cecil (the full
evidence, including the dump command, is in `TEST_PLAN.md` §A):

| Platform | By-name lookup | Exact signature |
| --- | --- | --- |
| **Twitch** | **yes** | `TwitchUserInfo TwitchGetUserInfoByLogin(string userLogin)` |
| YouTube | **none** | — |
| Kick | **none** | — |
| Trovo | **none** | — |

`TwitchUserInfo` derives from `BaseUserInfo`, which carries `UserName`, `UserLogin`, `UserId`,
`LastActive`, `PreviousActive`. `UserId` is the stable identity.

**There is no `YouTubeGetUserInfoByLogin`, no `KickGetUserInfoByLogin`, and no generic
`GetUserInfoByName`.** Do not add one and assume it compiles — it will not.

### The resolution order

`ResolveTarget()` tries, in order:

1. **`targetUserId`** — if Streamer.bot populated it, the target is that id on the robber's
   platform (or on `targetPlatform`, if that arg is present and different).
2. **`targetUserName` / `targetUser`** — a name to resolve.
3. **`input0`** — the old game's fallback argument.
4. **The chat message** — the first token after the command, with any leading `@` stripped.

A name is then resolved with `TwitchGetUserInfoByLogin`. That is the only name→id path in the
entire API.

### The consequence (the limitation you must know)

- **On Twitch**, `!rob @somebody` resolves anybody Twitch knows — including people who have never
  chatted. This is the normal path.
- **On YouTube and Kick**, there is no name→id lookup. A typed name can only resolve if
  Streamer.bot populated `targetUserId` (or `targetUserName` is paired with a `targetUserId`).
  Otherwise the reply is:

  > `@{robber}, I can't see them — they may need to chat first, or you mistyped the name.*

  That message is **expected behaviour**, not a bug. The honest fix is for the target to chat
  once so Streamer.bot has them, or to wire an "Add Target Info" action into the command so
  `targetUserId` is populated.

### Cross-platform policy (locked)

A robber may only target users on their own platform. The check is `target.platform !=
robber.platform`, and the reply is:

> `@{robber}, they're beyond your reach — different turf.`

**No points move, no vars are written, no overlay event fires.** There is no house funding and
no fractional cross-platform loot — a Twitch balance and a YouTube balance are two separate
ledgers and never touch.

Two signals can declare "different turf":

- `targetPlatform` (the old game's arg) naming a platform other than the robber's.
- A name that resolves on Twitch while the robber is on YouTube/Kick — the Twitch lookup is
  probed so the failure reads as "different turf" rather than a confusing "can't see them".

---

## 2. Create the action

1. Streamer.bot → **Actions** → **Create**.
2. Name it `Rob`.
3. Add a sub-action: **Execute Code** (the `CPHInline` / `Execute C# Code` sub-action type).
4. Open `Z:\HERMES\PROJECTS\rob\rob.cs` and paste the **entire file** into the code box.
5. **Compile.**

The file is self-contained: settings, game logic, overlay template, flavor and leaderboard
plumbing. There is nothing else to import and no extension dependency.

> **Do not paste `build\compile\rob.cs` or `build\test\rob.cs`.** Those are stub copies with
> `: CPHInlineBase` injected so they compile outside Streamer.bot. The deliverable at the project
> root declares a bare `public class CPHInline` — Streamer.bot injects the base class.

---

## 3. Create the command and paste its real ID

1. Streamer.bot → **Commands** → **Create**.
2. Name it `!rob`. Set it up as a **Chat** command on the platforms you want.
3. In the command's **Actions** tab, add the `Rob` action.
4. **Copy the command's ID** (the GUID shown on the command's edit page).
5. Open `rob.cs` and replace the placeholder on this line:

   ```csharp
   private const string RobCommandId = "00000000-0000-0000-0000-000000000000"; // !rob — PLACEHOLDER
   ```

6. Re-compile.

**Recreating a command changes its ID.** If `!rob` silently stops responding after you delete and
re-make the command, this constant is why.

### Wiring a target into the command (recommended)

To give the code a `targetUserId`, add an **Add Target Info** action to the command's action list
before the Execute Code sub-action. Streamer.bot's own variable list exposes `%targetUser%`,
`%targetUserName%`, `%targetUserId%` and `%targetUserProfileImageUrl%` when that action runs.

Without it, Twitch still works by name. YouTube and Kick need it (or a typed `targetUserId`).

### Command cooldown settings

The C# sets Streamer.bot's native cooldowns itself on every run:

```csharp
CPH.CommandSetGlobalCooldownDuration(RobCommandId, _cfg.GlobalCooldown);
CPH.CommandSetUserCooldownDuration(RobCommandId, _cfg.UserCooldown);
```

Both default to `0` (off) in `ROB-Settings.json`. Turn them on only if you want the native
"cooldown remaining" UX; the per-user `rob_cooldown` / `rob_jail_until` vars are the authoritative
gate either way, because they are what carry the RED HOT doubled jail.

---

## 4. Add the overlay to OBS

The overlay installs itself on the first `!rob` run. You will find it at:

```
C:\Streamer.bot\Chat Games\Rob\Overlay\rob_overlay.html
```

Add a **Browser Source**:

| Field | Value |
| --- | --- |
| Width | `1920` |
| Height | `1080` |
| Local file | `C:\Streamer.bot\Chat Games\Rob\Overlay\rob_overlay.html` |

The overlay paints a card in the top-left and leaves the rest of the canvas transparent. It is
completely inert while no heist is on screen.

**Theme: DreamGlass.** Frutiger-Aero glass: an aqua sky-wash and four drifting bokeh orbs behind
the card, a specular top-light, an inner card glow and a slow sheen sweep. There is deliberately
no `backdrop-filter` blur — an OBS browser source only ever sees its own page, so a real blur
would blur nothing but the page's own background; the dreamy read is built from in-page gradients
and glow. Palette: channel green `#2BA61E` + chartreuse `#CCCD25` on smoked charcoal `#0C1116`,
with `#E0503C` for busts and a derived aqua accent. The whole ambient layer is tinted by the
outcome — chartreuse on a heist, arrest-red on a bust. Palette knobs live in the
TROUBLESHOOTING.md tuning table.

**The palette is live.** Every knob above is applied at runtime from `rob_state.json` through a
CSS custom-property echo on `:root`. Those `:root` defaults are deliberately *plain* declarations:
an `!important` on a custom property cannot be overridden by an inline style, which would silently
pin the overlay to the skin defaults and ignore the settings file. If the palette ever looks stuck,
check `getComputedStyle(document.documentElement).getPropertyValue('--text')` in the browser
console — it must equal `OverlayTextColor`.

**Preview without OBS.** Open `Z:\HERMES\PROJECTS\rob\preview_glass.html` in a browser — it puts
the overlay over a busy test background so the in-page glass layers have something to play against.

**Useful URL parameters** (append to the file path):

| Param | Effect |
| --- | --- |
| `?position=center` / `?position=right` | Anchor the card |
| `?debug=1` | Corner badge showing poll age and event id |
| `?demo=1` | Scripted success → bust → crit-revenge reel — no game needed |

Examples:

```
C:\Streamer.bot\Chat Games\Rob\Overlay\rob_overlay.html?position=right
C:\Streamer.bot\Chat Games\Rob\Overlay\rob_overlay.html?demo=1
```

---

## 5. Settings file

```
C:\Streamer.bot\Chat Games\Rob\ROB-Settings.json
```

Created automatically on the first run with every value at its default, so it is safe to open and
hand-edit. Changing a value needs no recompile — it is re-read on every `!rob`.

The file is re-read from disk on every execution. If a value looks ignored, check you edited the
file in the **install** folder (`C:\Streamer.bot\...`), not the project folder.

---

## 6. Where the runtime files live

```
C:\Streamer.bot\Chat Games\Rob\
    ROB-Settings.json          settings (auto-created)
    Overlay\
        rob_overlay.html       overlay (auto-installed, versioned)
        rob_state.json         current event, polled at 500 ms
        flavor.json            ASCII card library (hand-editable)
        leaderboard.json       top 10, rewritten after every rob

C:\Streamer.bot\Chat Games\Logs\
    ROB-log-YYYY-MM-DD.txt     daily action log (if LogToFile = true)
```

---

## 7. Points variable

`LoadCurrencySettings()` resolves the points var in this order:

1. `currency_ProductSettings` global JSON → `pointsVar` / `pointsName`
2. `loyaltyPointsVariable` / `loyaltyPointsName` globals
3. `"points"` / `"Points"`

This is the same resolution Hold The Line and Crime use, so Rob reads whatever the channel's
loyalty system already calls its currency. Nothing to configure unless you run a custom points var.

---

## 8. Platforms and identity

`TwitchEnabled`, `YouTubeEnabled`, `KickEnabled` in the settings file.

**Identity is always `platform:userId`.** Every var name is namespaced by platform in the store,
and every timestamp is a UTC `long` tick value — never a string. A Twitch rob never touches a
YouTube balance, cooldown, heat, shield, or stat.

### Per-user vars

| Var | Type | Meaning |
| --- | --- | --- |
| `rob_cooldown` | long ticks | "not before" after a **success** (lay low) |
| `rob_jail_until` | long ticks | "not before" after a **bust** (slammer) |
| `rob_heat` | long | 0…`MaxHeat` |
| `rob_heat_time` | long ticks | last **success** — untouched by a bust |
| `rob_earned` | long | lifetime points stolen |
| `rob_lost` | long | lifetime points lost as the victim |
| `rob_fined` | long | lifetime points lost to fines |
| `rob_heists` | long | successful heists |
| `rob_busts` | long | times caught |
| `rob_besttake` | long | largest single steal |
| `rob_shield_until` | long ticks | victim-side "not before" |
| `rob_last_robbed_by` | string | `platform:uid\|ticks` — who robbed this victim last |
| `rob_pair_<platform>_<uid>` | long ticks | per-pair cooldown (robber-side) |

---

## 9. Quick smoke test

1. Set `Enabled = true`, `FreeGame = true` in `ROB-Settings.json`.
2. Type `!rob @yourself` in chat — you should get the self-rob line.
3. Type `!rob @somebody` — you should get a heist reply and the vault card should slide in.
4. Set `FreeGame = false` and run again — the balance should move.
5. On YouTube, type `!rob @somebody` with no target info wired — you should get the
   "I can't see them" line. That is the documented limitation, not a fault.

If step 3 produces a reply but no overlay, check the Browser Source path and that the file exists
at the path in §4.
