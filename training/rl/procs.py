"""Process plumbing on Windows: orphan cleanup, keep-awake, detached launch (RL-DESIGN §10.4).

Every function here exists because of a measured failure in the spike (MLAGENTS-SPIKE-RESULT):
  • friction #7 — a killed run leaves a python process holding the trainer port → the next run dies;
  • friction #5 — a trainer killed first can leave a player hung;
  • §10.4 — a hard-killed trainer leaves headless players burning CPU; sleep kills a session.
"""
from __future__ import annotations

import ctypes
import os
import subprocess
import sys
from contextlib import contextmanager
from pathlib import Path

import psutil

from rl import paths


def kill_orphans(port_range: range | None = None) -> list[str]:
    """Kill headless players from Training/builds and anything still listening on the trainer ports."""
    killed: list[str] = []
    builds = str(paths.BUILDS.resolve()).lower()
    me = os.getpid()
    for p in psutil.process_iter(["pid", "name", "exe"]):
        try:
            exe = (p.info.get("exe") or "").lower()
            if exe.startswith(builds) and p.pid != me:
                p.kill()
                killed.append(f"player pid {p.pid} ({Path(exe).name})")
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            continue

    if port_range:
        for c in psutil.net_connections(kind="tcp"):
            if c.status == psutil.CONN_LISTEN and c.laddr and c.laddr.port in port_range and c.pid and c.pid != me:
                try:
                    p = psutil.Process(c.pid)
                    name = p.name().lower()
                    if "python" in name or "mlagents" in name:
                        p.kill()
                        killed.append(f"trainer pid {c.pid} on port {c.laddr.port}")
                except (psutil.NoSuchProcess, psutil.AccessDenied):
                    continue
    return killed


def pid_alive(pid: int | None) -> bool:
    if not pid:
        return False
    try:
        return psutil.Process(pid).is_running() and psutil.Process(pid).status() != psutil.STATUS_ZOMBIE
    except psutil.NoSuchProcess:
        return False


# ---- keep the machine awake while a session runs (a request by this process, not a system setting)
_ES_CONTINUOUS = 0x80000000
_ES_SYSTEM_REQUIRED = 0x00000001


@contextmanager
def keep_awake():
    ok = False
    try:
        ok = bool(ctypes.windll.kernel32.SetThreadExecutionState(_ES_CONTINUOUS | _ES_SYSTEM_REQUIRED))
    except Exception:
        pass
    try:
        yield ok
    finally:
        try:
            ctypes.windll.kernel32.SetThreadExecutionState(_ES_CONTINUOUS)
        except Exception:
            pass


# ---- detached launch: the supervisor must outlive the terminal / Claude session that started it
_DETACHED = 0x00000008
_NEW_GROUP = 0x00000200
_NO_WINDOW = 0x08000000
_BREAKAWAY = 0x01000000


def spawn_detached(args: list[str], log_path: Path, cwd: Path, env: dict | None = None) -> int:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    log = open(log_path, "ab", buffering=0)
    base = dict(cwd=str(cwd), stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT, close_fds=True,
                env=env or os.environ.copy())
    # Breakaway lets it survive a parent that runs inside a job object (IDE terminals, agent shells);
    # not every job allows breakaway, so fall back to a plain detached process.
    for flags in (_DETACHED | _NEW_GROUP | _BREAKAWAY, _DETACHED | _NEW_GROUP):
        try:
            return subprocess.Popen(args, creationflags=flags, **base).pid
        except OSError:
            continue
    raise RuntimeError("could not start a detached process")


def python_exe() -> str:
    """The training venv's python (config/local.json), not whatever runs this CLI."""
    p = paths.local()["python"]
    return p if Path(p).exists() else sys.executable
