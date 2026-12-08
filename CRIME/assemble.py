"""Assemble the crime.cs stub copies.

The deliverable (Z:\\HERMES\\PROJECTS\\crime\\crime.cs) declares a bare
`public class CPHInline` because Streamer.bot injects `: CPHInlineBase` itself.
The compile/test stub copies need that base class spelled out so that static
access to the instance `CPH` property fails with CS0120 exactly as it does in
the real compiler.
"""
import pathlib
import re

root = pathlib.Path(r"Z:\HERMES\PROJECTS\crime")
source = (root / "crime.cs").read_text(encoding="utf-8")

stub_source, n = re.subn(
    r"public\s+class\s+CPHInline\s*\r?\n\{",
    "public class CPHInline : CPHInlineBase\r\n{",
    source,
    count=1,
)
assert n == 1, "could not find the CPHInline class declaration"

for sub in ["compile", "test"]:
    d = root / "build" / sub
    d.mkdir(parents=True, exist_ok=True)
    (d / "crime.cs").write_text(stub_source, encoding="utf-8")

print("wrote stub copies with injected CPHInlineBase")
print("deliverable lines:", source.count("\n") + 1)
