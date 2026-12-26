"""Run the fixture host with a GET-only Graph boundary. Never capture private content."""
from pathlib import Path
import os, sys
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "bench"))
from windows_gui import App, Desktop

if not os.environ.get("LETTER_TEST_SUBJECT", "").strip():
    raise SystemExit("Set LETTER_TEST_SUBJECT to the subject of an already-read test message.")
folder=Path(sys.argv[1]).resolve()
assert (folder/"mail"/"Hybrid.Tests.dll").is_file()
os.environ.pop("LETTER_TEST_DIR",None)
os.environ["LETTER_READONLY_UI"]="1"
os.environ["SLINT_SCALE_FACTOR"]="1"
dest=folder.parent/"build"/"readonly.log"
dest.parent.mkdir(parents=True, exist_ok=True)
with Desktop() as desk, dest.open("wb") as log, App(desk,folder/"Letter-Hybrid.exe",[],log) as app:
    if not app.exited(71000): raise RuntimeError("Read-only validation timeout")
    code=app.code()
report=dest.read_text(errors="replace")
for line in report.splitlines():
    if line.startswith(("Native read-only","Qt rendered","READ-ONLY","Validation failed","Previous test")):
        print(line)
if code or "READ-ONLY UI PASSED." not in report: raise SystemExit(1)
