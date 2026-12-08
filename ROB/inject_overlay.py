"""Inject build/overlay_template.html into rob.cs as the embedded OverlayAssets
verbatim string. The deliverable must be self-contained (Streamer.bot pastes one
file), so the overlay travels inside the C# exactly as crime.cs does it.
"""
import pathlib
import re

root = pathlib.Path(r"Z:\HERMES\PROJECTS\rob")
source_path = root / "rob.cs"
html_path = root / "build" / "overlay_template.html"

source = source_path.read_text(encoding="utf-8")
html = html_path.read_text(encoding="utf-8")

# A C# verbatim string doubles every double-quote.
escaped = html.replace('"', '""')
if '@"' in escaped:
    raise SystemExit("HTML contains a verbatim-string terminator; fix the template")

block = (
    "    // ---------------------------------------------------------------------\n"
    "    //  Embedded overlay template\n"
    "    // ---------------------------------------------------------------------\n"
    "\n"
    "    private static class OverlayAssets\n"
    "    {\n"
    '        public static readonly string HtmlTemplate = @"' + escaped + '";\n'
    "    }\n"
)

# Idempotent: drop any previously injected block before inserting a fresh one.
# The HTML is written as a single physical line (verbatim string), and the escaped
# HTML can never contain the sequence `";`, so this match is unambiguous.
BLOCK_RE = re.compile(
    r"    // -{5,}\r?\n"
    r"    //  Embedded overlay template\r?\n"
    r"    // -{5,}\r?\n"
    r"\r?\n"
    r"    private static class OverlayAssets\r?\n"
    r"    \{\r?\n"
    r'        public static readonly string HtmlTemplate = @"[\s\S]*?";\r?\n'
    r"    \}\r?\n"
)
source, removed = BLOCK_RE.subn("", source)
if removed:
    print("removed %d stale embedded overlay block(s)" % removed)
source = re.sub(r"\n{3,}", "\n\n", source)

# Insert before the final closing brace of CPHInline (the last '}' in the file).
idx = source.rstrip().rfind("\n}")
if idx < 0:
    raise SystemExit("could not find the final class brace")
source = source[:idx] + "\n\n" + block + source[idx:]

source_path.write_text(source, encoding="utf-8")
print("injected", len(html), "bytes of overlay into rob.cs")
print("rob.cs lines:", source.count("\n") + 1)
