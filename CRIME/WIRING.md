# CRIME — Wiring Guide

One command (`!crime`) → one action → one **Execute C# Code** sub-action. No ticker, no
subcommands, no external extensions.

---

## 1. Create the action

1. Streamer.bot → **Actions** → **Create**.
2. Name it `Crime`.
3. Add a sub-action: **Execute Code** (the `CPHInline` / `Execute C# Code` sub-action type).
4. Open `Z:\HERMES\PROJECTS\crime\crime.cs` and paste the **entire file** into the code box.
5. **Compile.**

The file is self-contained: settings, game logic, overlay template, flavor and leaderboard
plumbing. There is nothing else to import and no extension dependency.

> **Do not paste `build\compile\crime.cs` or `build\test\crime.cs`.** Those are stub copies
> with `: CPHInlineBase` injected so they compile outside Streamer.bot. The deliverable at the
> project root declares a bare `public class CPHInline` — Streamer.bot injects the base class.

---

## 2. Create the command and paste its real ID

1. Streamer.bot → **Commands** → **Create**.
2. Name it `!crime`. Set it up as a **Chat** command on the platforms you want.
3. In the command's **Actions** tab, add the `Crime` action.
4. **Copy the command's ID** (the GUID shown on the command's edit page).
5. Open `crime.cs` and replace the placeholder on this line:

   ```csharp
   private const string CrimeCommandId = "3c9d0a03-1e2c-466c-9b83-4e3dd8d5180a"; // !crime
   ```

   The ID above is the one supplied with the brief. If you recreated the command, it changed —
   paste the new one.
6. Re-compile.

**Recreating a command changes its ID.** If `!crime` silently stops responding after you delete
and re-make the command, this constant is why.

### Command cooldown settings

The C# sets Streamer.bot's native cooldowns itself on every run:

```csharp
CPH.CommandSetGlobalCooldownDuration(CrimeCommandId, _cfg.GlobalCooldown);
CPH.CommandSetUserCooldownDuration(CrimeCommandId, _cfg.UserCooldown);
```

Both default to `0` (off) in `CRM-Settings.json`. Turn them on only if you want the native
"cooldown remaining" UX; the per-user `crm_cooldown` var is the authoritative gate either way,
because it is what carries the doubled-cooldown rap-sheet penalty.

---

## 3. Add the overlay to OBS

The overlay installs itself on the first `!crime` run. You will find it at:

```
C:\Streamer.bot\Chat Games\Crime\Overlay\crime_overlay.html
```

Add a **Browser Source**:

| Field | Value |
| --- | --- |
| Width | `1920` |
| Height | `1080` |
| Local file | `C:\Streamer.bot\Chat Games\Crime\Overlay\crime_overlay.html` |

The overlay paints a card in the top-left and leaves the rest of the canvas transparent. It is
completely inert while no crime is on screen.

**Theme: DREAMGLASS.** Frutiger-Aero glass: an aqua sky-wash and four drifting bokeh orbs
behind the card, a specular top-light, an inner aqua glow, and a slow sheen sweep across the
card every ~13 s. The outcome tints the wash — chartreuse on a clean getaway, arrest-red on a
bust. Identity accents stay the channel's: channel green `#2BA61E` + chartreuse `#CCCD25`, with
`#E0503C` for arrests and the ASCII poster as the soul.

There is deliberately **no `backdrop-filter` blur**: an OBS browser source only ever sees its own
page, so a real blur would blur nothing but the page's own background. The whole dreamy read is
built in-page (layered gradients, inner glow, blurred orbs, sheen), so it reads the same over a
bright scene and a near-black one. The aqua accent is derived from `OverlayBorderColor` unless
you pin `OverlayAccentColor`. Palette knobs live in the TROUBLESHOOTING.md tuning table.

**Preview without OBS.** Open `Z:\HERMES\PROJECTS\crime\preview_busy.html` or
`preview_dark.html` in a browser — they put the overlay over a bright busy scene and a
near-black scene respectively.

**Useful URL parameters** (append to the file path):

| Param | Effect |
| --- | --- |
| `?position=center` / `?position=right` | Anchor the card |
| `?debug=1` | Corner badge showing poll age and event id |
| `?demo=1` | Scripted success/arrest reel — no game needed |

Examples:

```
C:\Streamer.bot\Chat Games\Crime\Overlay\crime_overlay.html?position=right
C:\Streamer.bot\Chat Games\Crime\Overlay\crime_overlay.html?demo=1
```

---

## 4. Settings file

```
C:\Streamer.bot\Chat Games\Crime\CRM-Settings.json
```

Created automatically on the first run with every value at its default, so it is safe to open
and hand-edit. Changing a value needs no recompile — it is re-read on every `!crime`.

The file is re-read from disk on every execution. If a value looks ignored, check you edited the
file in the **install** folder (`C:\Streamer.bot\...`), not the project folder.

---

## 5. Where the runtime files live

```
C:\Streamer.bot\Chat Games\Crime\
    CRM-Settings.json          settings (auto-created)
    Overlay\
        crime_overlay.html     overlay (auto-installed, versioned)
        crime_state.json       current event, polled at 500 ms
        flavor.json            ASCII card library (hand-editable; delete to regenerate)
        leaderboard.json       top 10, rewritten after every crime

C:\Streamer.bot\Chat Games\Logs\
    CRM-log-YYYY-MM-DD.txt     daily action log (if LogToFile = true)
```

---

## 6. Points variable

`LoadCurrencySettings()` resolves the points var in this order:

1. `currency_ProductSettings` global JSON → `pointsVar` / `pointsName`
2. `loyaltyPointsVariable` / `loyaltyPointsName` globals
3. `"points"` / `"Points"`

This is the same resolution Hold The Line uses, so Crime reads whatever the channel's loyalty
system already calls its currency. Nothing to configure unless you run a custom points var.

---

## 7. Platforms

`TwitchEnabled`, `YouTubeEnabled`, `KickEnabled` in the settings file. A crime on one platform
never touches another platform's balance, cooldown, strikes, or streak — identity is always
`platform:userId`.

---

## 8. Quick smoke test

1. Set `Enabled = true`, `FreeGame = true` in `CRM-Settings.json`.
2. Type `!crime` in chat.
3. You should get a chat reply and the police-report card should slide in on the overlay.
4. Set `FreeGame = false` and run again — the balance should move.

If step 3 produces a reply but no overlay, check the Browser Source path and that the file
exists at the path in §3.
