"""Record the files owned by a portable server release."""

from pathlib import Path
import sys

payload = Path(sys.argv[1])
manifest = ".manga-organizer-payload"
files = sorted(
    {manifest} | {path.relative_to(payload).as_posix() for path in payload.rglob("*") if path.is_file()}
)
(payload / manifest).write_text("\n".join(files) + "\n", encoding="utf-8")
