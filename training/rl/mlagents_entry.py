"""Run `mlagents-learn` with a file-based graceful stop.

WHY. The supervisor runs detached, with no console, so it cannot send Ctrl+C (Windows console control
events need a shared console). But Ctrl+C is the only stop that makes mlagents save a final checkpoint
and export ONNX — a hard kill loses everything since the last checkpoint (spike friction #9, RL-DESIGN
§10.3). So this wrapper watches for a stop file and raises KeyboardInterrupt in the trainer's main
thread; mlagents' TrainerController catches it and runs `_save_models()` in its `finally`, then closes
the environments — the same path as a human pressing Ctrl+C.

It also installs `rl.demo_fix` first, so behaviour cloning pairs each demo observation with the action decided
at that step (ML-Agents records the previous one).

Usage (by the supervisor):  RL_STOP_FILE=<path> python -m rl.mlagents_entry <mlagents-learn args…>
"""
from __future__ import annotations

import _thread
import os
import sys
import threading
import time


def _watch(stop_file: str) -> None:
    while True:
        if os.path.exists(stop_file):
            # Interrupt FIRST: if the supervisor is gone, printing to its dead pipe raises and the stop is lost.
            _thread.interrupt_main()
            try:
                print("[rl] stop requested — interrupting the trainer so it saves a final checkpoint", flush=True)
            except (OSError, ValueError):
                pass
            return
        time.sleep(2)


def main() -> None:
    stop_file = os.environ.get("RL_STOP_FILE")
    if stop_file:
        threading.Thread(target=_watch, args=(stop_file,), daemon=True).start()
    # Behaviour cloning must read (obs_t, action_t), not ML-Agents' recorded (obs_t, action_{t-1}) — rl/demo_fix.py.
    from rl import demo_fix
    demo_fix.install()
    from mlagents.trainers.learn import main as learn_main
    sys.argv = ["mlagents-learn", *sys.argv[1:]]
    learn_main()


if __name__ == "__main__":
    main()
