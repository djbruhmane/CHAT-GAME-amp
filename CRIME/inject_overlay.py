"""Inject overlay_glass.html into crime.cs as the embedded HtmlTemplate.

The deliverable must be self-contained (one paste into Streamer.bot), so the
overlay HTML lives inside the C# as a verbatim string. This keeps a readable
source copy at overlay_glass.html and regenerates the embedded copy.
"""
import pathlib
import re

root = pathlib.Path(r"Z:\HERMES\PROJECTS\crime")
cs = root / "crime.cs"
html = (root / "dreamglass_overlay.html").read_text(encoding="utf-8")

source = cs.read_text(encoding="utf-8")

start_marker = 'public static readonly string HtmlTemplate = @"'
close_quote = '"'   # the closing C# quote

i = source.index(start_marker) + len(start_marker)
end = source.index('</html>', i) + len('</html>')

# Skip any whitespace between the template's last tag and the closing quote so
# a template with or without a trailing newline both splice cleanly.
k = end
while k < len(source) and source[k] in ' \t\r\n':
    k += 1
assert source[k] == close_quote, repr(source[k-20:k+5])

# C# verbatim string: every literal " becomes ""
escaped = html.rstrip('\r\n').replace('"', '""')
new_source = source[:i] + escaped + source[k:]

# Keep the asset version in step with the template marker.
new_source, n = re.subn(
    r"private const int OverlayAssetVersion = \d+;",
    "private const int OverlayAssetVersion = 4;",
    new_source,
    count=1,
)
assert n == 1, "OverlayAssetVersion not found"

cs.write_text(new_source, encoding="utf-8")
print("injected", len(html), "chars of HTML ->", len(escaped), "escaped")
print("OverlayAssetVersion -> 4")
print("marker count:", new_source.count("crm-overlay-version: 4"))
