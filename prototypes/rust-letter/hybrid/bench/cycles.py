"""Separate sustained-use check. Every measured checkpoint returns to the same poster."""
import argparse
import csv
import hashlib
import json
from pathlib import Path
import tempfile
from compare import DEFAULT, OUT, ORDERS, LABELS, READS, paths, prepare, memory_sample
from windows_gui import App, Desktop, frame, click, window

CHECKPOINTS = (10, 50, 100, 250, 500)
ROUNDS = 4

def session(desk, exe, name, trial):
    with tempfile.TemporaryDirectory(prefix="LetterCycles-") as tmp:
        path = Path(tmp) / "frames.jsonl"
        args = ['--bench', '--size=1440x900', '--case=film', '--report='+tmp]
        if name == "System":
            args.append('--system-fonts')
        with (Path(tmp) / 'run.log').open('wb') as log, App(desk, exe, args, log) as app:
            init = frame(app, path, 0)
            assert init["action"] == "init" and init["selected"] == 0
            hwnd = window(desk, app)
            for i in range(1, CHECKPOINTS[-1]+1):
                _, item, y = READS[(i-1) % len(READS)]
                click(hwnd, 380, y)
                info = frame(app, path, i)
                if info["selected"] != item or info["action"] != "open":
                    raise RuntimeError(f"{name} selection {i}: unexpected frame {info}")
                if i in CHECKPOINTS:
                    assert item == 0
                    yield dict(trial=trial, toolkit=name, selections=i, **memory_sample(app, .3, .05))
            log.flush()
            if log.tell():
                raise RuntimeError((Path(tmp)/'run.log').read_text(errors='replace')[:500])

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', type=Path, default=OUT)
    parser.add_argument('--prior', type=Path, default=DEFAULT)
    cfg = parser.parse_args()
    prepare()
    exes = paths(cfg.prior, cfg.root)
    data = cfg.root / 'data'
    results = json.loads((data / 'summary.json').read_text())
    for name, exe in exes.items():
        assert hashlib.sha256(exe.read_bytes()).hexdigest() == results['system']['sha256'][name]
    with Desktop() as desk, (data/'cycles.csv').open('w', newline='', encoding='utf-8') as stream:
        writer = None
        for trial, order in enumerate(ORDERS, 1):
            for n in order:
                name = LABELS[n]
                samples = list(session(desk, exes[name], name, trial))
                if writer is None:
                    writer = csv.DictWriter(stream, fieldnames=list(samples[0]))
                    writer.writeheader()
                writer.writerows(samples)
                stream.flush()
                print(trial, name, [round(m['private_ws'], 2) for m in samples], flush=True)
    print(f"{ROUNDS*len(LABELS)*CHECKPOINTS[-1]} message selections checked.")

if __name__ == "__main__":
    main()
