"""Build the DREAMGLASS browser-pass fixtures: the overlay extracted from
crime.cs, one state per card, a worst-case state, and two preview harnesses
(busy bright + near-black). Run from Z:\\HERMES\\PROJECTS\\crime.
"""
import pathlib
import json
import re
import time

root = pathlib.Path(r"Z:\HERMES\PROJECTS\crime")
out = root / "build" / "browser"
out.mkdir(parents=True, exist_ok=True)
(out / "shots").mkdir(exist_ok=True)

src = (root / "crime.cs").read_text(encoding="utf-8")
html = re.search(r'HtmlTemplate = @"(.*)";\r?\n    \}', src, re.S).group(1).replace('""', '"')
(out / "crime_overlay.html").write_text(html, encoding="utf-8")

# The accent the C# derives from the default border, read from a real run.
accent = "#80B8CC"
try:
    live = json.loads((root / "build" / "test" / "bin" / "Debug" / "net48" / "Chat Games"
                       / "Crime" / "Overlay" / "crime_state.json").read_text(encoding="utf-8"))
    accent = live.get("accentColor") or accent
except Exception:
    pass

VAULT = "+========================================================+\n|                  * * *  WANTED  * * *                  |\n|--------------------------------------------------------|\n|ROBBER drewdj4                                          |\n|CRIME scammed a viewer                                  |\n|TIER Petty                                              |\n|--------------------------------------------------------|\n+========================================================+"
VAULT_LONG = ("+========================================================+\n"
              "|                  * * *  WANTED  * * *                  |\n"
              "|--------------------------------------------------------|\n"
              "|ROBBER extremely_long_username_that_keeps_going_forever\n"
              "|CRIME    running an absolutely enormous ponzi scheme on  |\n"
              "|TIER     Heist                                             |\n"
              "|--------------------------------------------------------|\n"
              "+========================================================+")
BANNER_OK = "+========================================================+\n|  C L E A N   G E T A W A Y                             |\n|  The take is yours.                                    |\n+========================================================+"
BANNER_BUST = "+========================================================+\n|  B U S T E D                                             |\n|  The fine is paid.                                     |\n+========================================================+"
BANNER_CRIT = "+========================================================+\n|  C R I T I C A L !                                       |\n|  A perfect crime.                                      |\n+========================================================+"

base = {
    "platform": "twitch", "crit": False, "amount": 0, "balance": 0,
    "strikes": 0, "streak": 0, "maxStrikes": 3, "streakThreshold": 3,
    "cooldownMin": 15, "holdSec": 8,
    "scale": 1.0, "fontScale": 1.0, "animations": True,
    "textColor": "#E9EEF3", "panelColor": "#0C1116", "borderColor": "#2BA61E",
    "successColor": "#CCCD25", "dangerColor": "#E0503C", "accentColor": accent,
    "mostWanted": [
        {"user": "drewdj4", "label": "1,204 Points"},
        {"user": "chatgremlin", "label": "980 Points"},
    ],
}


def state(**kw):
    s = dict(base)
    s.update(kw)
    s["expiresAtMs"] = int(time.time() * 1000) + 8000
    return s


fixtures = {
    "state_success.json": state(
        active=True, eventId=101, result="success", amount=34, balance=1204,
        tier="Pro", strikes=0, streak=4, card=VAULT, banner=BANNER_OK),
    "state_bust.json": state(
        active=True, eventId=102, result="fail", crit=True, amount=96, balance=1108,
        tier="Heist", strikes=3, streak=0, card=VAULT, banner=BANNER_BUST),
    "state_crit.json": state(
        active=True, eventId=103, result="success", crit=True, amount=240, balance=1348,
        tier="Heist", strikes=2, streak=1, card=VAULT, banner=BANNER_CRIT),
    "state_long.json": state(
        active=True, eventId=104, result="success", amount=88, balance=9002,
        tier="Heist", strikes=1, streak=2, card=VAULT_LONG, banner=BANNER_OK),
    "state_idle.json": state(active=False, eventId=0, result="", tier="", card="", banner=""),
}
for name, obj in fixtures.items():
    (out / name).write_text(json.dumps(obj, indent=2), encoding="utf-8")
# the live file the overlay polls, seeded from the success fixture
(out / "crime_state.json").write_text(
    (out / "state_success.json").read_text(encoding="utf-8"), encoding="utf-8")

BUSY = """<!DOCTYPE html>
<!-- Preview harness: a bright, busy scene so the glass has something to read
     against. Not part of the deliverable. -->
<html lang="en">
<head>
<meta charset="UTF-8">
<title>Crime DREAMGLASS — busy preview</title>
<style>
  html, body { margin: 0; height: 100%; overflow: hidden; background: #111; }
  #bg {
    position: absolute; inset: 0;
    background:
      radial-gradient(circle at 18% 22%, #ff5f6d 0%, transparent 42%),
      radial-gradient(circle at 78% 28%, #ffc371 0%, transparent 38%),
      radial-gradient(circle at 58% 82%, #4b79a1 0%, transparent 48%),
      radial-gradient(circle at 28% 88%, #6b4b8a 0%, transparent 42%),
      radial-gradient(circle at 92% 62%, #39b56a 0%, transparent 36%),
      linear-gradient(135deg, #2c3e50, #0b0f13);
  }
  #bg::after {
    content: ''; position: absolute; inset: 0;
    background-image:
      repeating-linear-gradient(45deg, rgba(255,255,255,0.08) 0 14px, transparent 14px 28px),
      repeating-linear-gradient(-45deg, rgba(255,255,255,0.07) 0 14px, transparent 14px 28px);
  }
  #overlay { position: absolute; inset: 0; width: 100%; height: 100%; border: 0; background: transparent; }
</style>
</head>
<body>
  <div id="bg"></div>
  <iframe id="overlay" src="crime_overlay.html?debug=1"></iframe>
</body>
</html>
"""

DARK = BUSY.replace("busy preview", "dark preview").replace(
    """    background:
      radial-gradient(circle at 18% 22%, #ff5f6d 0%, transparent 42%),
      radial-gradient(circle at 78% 28%, #ffc371 0%, transparent 38%),
      radial-gradient(circle at 58% 82%, #4b79a1 0%, transparent 48%),
      radial-gradient(circle at 28% 88%, #6b4b8a 0%, transparent 42%),
      radial-gradient(circle at 92% 62%, #39b56a 0%, transparent 36%),
      linear-gradient(135deg, #2c3e50, #0b0f13);""",
    """    background:
      radial-gradient(circle at 30% 30%, #16202c 0%, transparent 55%),
      radial-gradient(circle at 75% 70%, #101820 0%, transparent 50%),
      linear-gradient(135deg, #05080b, #020304);""").replace(
    """    background-image:
      repeating-linear-gradient(45deg, rgba(255,255,255,0.08) 0 14px, transparent 14px 28px),
      repeating-linear-gradient(-45deg, rgba(255,255,255,0.07) 0 14px, transparent 14px 28px);""",
    """    background-image:
      repeating-linear-gradient(45deg, rgba(255,255,255,0.02) 0 14px, transparent 14px 28px);""")

(out / "preview_busy.html").write_text(BUSY, encoding="utf-8")
(out / "preview_dark.html").write_text(DARK, encoding="utf-8")
print("fixtures written to", out)
print("accent used:", accent)
for p in sorted(out.iterdir()):
    if p.is_file():
        print("  ", p.name, p.stat().st_size)
