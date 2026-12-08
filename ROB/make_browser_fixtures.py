"""Build the browser-pass fixtures: real state files for each card state plus a
busy-background preview harness. Run from Z:\\HERMES\\PROJECTS\\rob.
"""
import pathlib
import json
import time

root = pathlib.Path(r"Z:\HERMES\PROJECTS\rob")
out = root / "build" / "browser"
out.mkdir(parents=True, exist_ok=True)

# The embedded overlay, extracted from the deliverable.
import re
src = (root / "rob.cs").read_text(encoding="utf-8")
html = re.search(r'HtmlTemplate = @"(.*)";\r?\n    \}', src, re.S).group(1).replace('""', '"')
(out / "rob_overlay.html").write_text(html, encoding="utf-8")

VAULT = "+==================================+\n|        H E I S T   R E P O R T   |\n+==================================+\n| ROBBER  drewdj4                   |\n| VICTIM  chatgremlin               |\n| TAKE    +42                       |\n| HEAT    ●●○○○                     |\n+==================================+"
BANNER_OK = "+==================================+\n|        CLEAN GETAWAY              |\n|   The take is yours.             |\n+==================================+"
BANNER_BUST = "+==================================+\n|        BUSTED                     |\n|   The fine is paid.              |\n+==================================+"
BANNER_REVENGE = "+==================================+\n|        REVENGE                    |\n|   The score is settled.          |\n+==================================+"

base = {
    "platform": "twitch",
    "crit": False,
    "revenge": False,
    "redHot": False,
    "amount": 0,
    "fine": 0,
    "robberBal": 0,
    "victimBal": 0,
    "heat": 0,
    "maxHeat": 5,
    "jailMinutes": 0,
    "cooldownMinutes": 0,
    "shieldMinutes": 60,
    "revengeWindowHours": 24,
    "pairCooldownMinutes": 120,
    "holdSec": 8,
    "scale": 1.0,
    "fontScale": 1.0,
    "animations": True,
    "textColor": "#E9EEF3",
    "panelColor": "#0C1116",
    "borderColor": "#2BA61E",
    "successColor": "#CCCD25",
    "dangerColor": "#E0503C",
    "accentColor": "#98D5E5",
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
    "rob_state.json": state(
        active=True, eventId=101, robber="drewdj4", victim="chatgremlin",
        result="success", amount=42, robberBal=1204, victimBal=78, heat=2,
        cooldownMinutes=30, card=VAULT, banner=BANNER_OK),
    "state_success.json": state(
        active=True, eventId=101, robber="drewdj4", victim="chatgremlin",
        result="success", amount=42, robberBal=1204, victimBal=78, heat=2,
        cooldownMinutes=30, card=VAULT, banner=BANNER_OK),
    "state_bust.json": state(
        active=True, eventId=102, robber="drewdj4", victim="chatgremlin",
        result="fail", fine=240, robberBal=964, victimBal=120, heat=0,
        jailMinutes=45, card=VAULT.replace("+42", "-240"), banner=BANNER_BUST),
    "state_crit_revenge.json": state(
        active=True, eventId=103, robber="chatgremlin", victim="drewdj4",
        result="success", crit=True, revenge=True, redHot=True, amount=300,
        robberBal=1264, victimBal=0, heat=5, cooldownMinutes=30,
        card=VAULT.replace("drewdj4", "chatgremlin").replace("chatgremlin               |", "drewdj4                    |").replace("+42", "+300").replace("●●○○○", "●●●●●"),
        banner=BANNER_REVENGE),
    "state_idle.json": state(active=False, eventId=0, robber="", victim="",
        result="", card="", banner=""),
}

for name, obj in fixtures.items():
    (out / name).write_text(json.dumps(obj, indent=2), encoding="utf-8")

# A busy background so the backdrop-filter blur has something to work on.
preview = """<!DOCTYPE html>
<!-- Preview harness: puts the overlay over a busy background so the glass
     backdrop-filter has something to blur. Not part of the deliverable. -->
<html lang="en">
<head>
<meta charset="UTF-8">
<title>Rob overlay &mdash; glass preview</title>
<style>
  html, body { margin: 0; height: 100%; overflow: hidden; background: #111; }
  #bg {
    position: absolute; inset: 0;
    background:
      radial-gradient(circle at 20% 25%, #ff5f6d 0%, transparent 45%),
      radial-gradient(circle at 75% 30%, #ffc371 0%, transparent 40%),
      radial-gradient(circle at 55% 80%, #4b79a1 0%, transparent 50%),
      radial-gradient(circle at 30% 85%, #6b4b8a 0%, transparent 45%),
      linear-gradient(135deg, #2c3e50, #0b0f13);
  }
  #bg::after {
    content: ''; position: absolute; inset: 0;
    background-image:
      repeating-linear-gradient(45deg, rgba(255,255,255,0.06) 0 12px, transparent 12px 24px),
      repeating-linear-gradient(-45deg, rgba(255,255,255,0.05) 0 12px, transparent 12px 24px);
  }
  #overlay {
    position: absolute; inset: 0; width: 100%; height: 100%;
    border: 0; background: transparent;
  }
</style>
</head>
<body>
  <div id="bg"></div>
  <iframe id="overlay" src="rob_overlay.html?debug=1"></iframe>
</body>
</html>
"""
(root / "preview_glass.html").write_text(preview, encoding="utf-8")
print("fixtures written to", out)
for p in sorted(out.iterdir()):
    print("  ", p.name, p.stat().st_size)
