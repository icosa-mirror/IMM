#!/usr/bin/env python3
"""Run the Unity D3D12 OpenXR smoke against a locally installed Meta XR Simulator."""

from __future__ import annotations

import argparse
import ctypes
import json
import os
import re
import shutil
import subprocess
import sys
import time
import uuid
from contextlib import contextmanager, nullcontext
from ctypes import wintypes
from pathlib import Path


MARKER = "[IMM_URP_XR_SMOKE]"
RUNTIME_NAME = re.compile(r"Runtime Name:\s*Meta XR Simulator\s*$", re.MULTILINE)
PASS_MARKERS = (
    "PASS OpenXR display started",
    "PASS zero managed allocations",
    "PASS stereo Unity opaque and transparent depth composition.",
    "PASS simulator head turn moved paint in both eyes.",
    "PASS api=Direct3D12 attributedStereoFrames=120 nativeSceneEventsPerFrame=1 displayPasses=1 views=2",
)


def read_log(path: Path) -> str:
    return path.read_text(encoding="utf-8", errors="replace") if path.is_file() else ""


def has_marker(log: str, run_id: str, message: str) -> bool:
    return any(f"{MARKER} {message}" in line and f"run={run_id}" in line for line in log.splitlines())


def verify_evidence(log: str, directory: Path, run_id: str) -> None:
    if not RUNTIME_NAME.search(log):
        raise RuntimeError("Unity did not report Meta XR Simulator as its OpenXR runtime.")
    if f"{MARKER} FAIL" in log:
        raise RuntimeError("Unity reported an XR smoke failure.")
    for marker in PASS_MARKERS:
        if not has_marker(log, run_id, marker):
            raise RuntimeError(f"Missing XR smoke evidence: {marker}")
    captures = [directory / "mirror.png"]
    eye_directory = directory / f"imm-urp-xr-{run_id}"
    names = [*(f"depth-{phase}" for phase in range(7)), "motion-before", "motion-after"]
    captures.extend(eye_directory / f"{name}-eye-{eye}.png" for name in names for eye in range(2))
    for capture in captures:
        if not capture.is_file() or not capture.stat().st_size:
            raise RuntimeError(f"Missing eye or mirror capture: {capture}")


def turn_head(frontend_pid: int) -> None:
    # Target the visible window of the simulator started by this run. SendInput
    # requires a foreground window in an interactive Windows session.
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    enum_callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user32.GetForegroundWindow.restype = wintypes.HWND
    user32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user32.IsWindowVisible.argtypes = [wintypes.HWND]
    user32.GetWindowTextLengthW.argtypes = [wintypes.HWND]
    user32.SetForegroundWindow.argtypes = [wintypes.HWND]
    user32.EnumWindows.argtypes = [enum_callback, wintypes.LPARAM]
    windows = []

    @enum_callback
    def find_window(window, _):
        process = wintypes.DWORD()
        user32.GetWindowThreadProcessId(window, ctypes.byref(process))
        if process.value == frontend_pid and user32.IsWindowVisible(window) and user32.GetWindowTextLengthW(window):
            windows.append(window)
        return True

    user32.EnumWindows(find_window, 0)
    if not windows:
        raise RuntimeError("No interactive window for the Meta XR Simulator process started by CI.")
    window = windows[0]
    user32.SetForegroundWindow(window)
    for _ in range(20):
        if user32.GetForegroundWindow() == window:
            break
        time.sleep(0.05)
    else:
        raise RuntimeError("Could not focus the CI-owned Meta XR Simulator window.")

    class KeyboardInput(ctypes.Structure):
        _fields_ = [("virtual_key", wintypes.WORD), ("scan_code", wintypes.WORD),
                    ("flags", wintypes.DWORD), ("time", wintypes.DWORD), ("extra", ctypes.c_size_t)]

    class MouseInput(ctypes.Structure):
        _fields_ = [("x", wintypes.LONG), ("y", wintypes.LONG), ("data", wintypes.DWORD),
                    ("flags", wintypes.DWORD), ("time", wintypes.DWORD), ("extra", ctypes.c_size_t)]

    class InputData(ctypes.Union):
        _fields_ = [("keyboard", KeyboardInput), ("mouse", MouseInput)]

    class Input(ctypes.Structure):
        _fields_ = [("type", wintypes.DWORD), ("data", InputData)]

    user32.SendInput.argtypes = [wintypes.UINT, ctypes.POINTER(Input), ctypes.c_int]
    user32.SendInput.restype = wintypes.UINT

    def send_key(flags: int) -> None:
        # VK_RIGHT, KEYEVENTF_EXTENDEDKEY. The simulator binds Right to head yaw.
        event = Input(1, InputData(keyboard=KeyboardInput(0x27, 0, flags | 1, 0, 0)))
        if user32.SendInput(1, ctypes.byref(event), ctypes.sizeof(event)) != 1:
            raise RuntimeError(f"Simulator key input failed (Win32 {ctypes.get_last_error()}).")

    send_key(0)
    try:
        time.sleep(0.2)
    finally:
        send_key(2)  # KEYEVENTF_KEYUP


def stop_process(process: subprocess.Popen) -> None:
    if process.poll() is None:
        process.terminate()
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=5)


def collect_runtime_logs(appdata: Path, evidence: Path, unity_pid: int) -> None:
    # Meta includes the player PID in the runtime log name. Keep logs from
    # other applications or previous jobs off the uploaded artifact.
    logs = appdata / "MetaXR" / "MetaXrSimulator" / "logs"
    for log in logs.glob(f"meta_xrsim_*_{unity_pid}.log"):
        destination = evidence / "meta-runtime-logs"
        destination.mkdir(exist_ok=True)
        shutil.copy2(log, destination / log.name)


def simulator_paths(info: dict) -> tuple[Path, Path]:
    install_root = Path(info["install_path"]).resolve()
    if not install_root.is_dir():
        raise RuntimeError(f"Meta XR Simulator installation is missing: {install_root}")
    frontend = install_root / "MetaXRSimulator.exe"
    if not frontend.is_file():
        frontends = sorted(install_root.rglob("MetaXRSimulator.exe"))
        if len(frontends) != 1:
            raise RuntimeError(f"Expected one Meta XR Simulator frontend under {install_root}, found {frontends}.")
        frontend = frontends[0]
    # Meta VR CLI 1.11 reports a null runtime_manifest on a fresh Windows
    # install. The loader accepts the manifest from the installed directory.
    candidates = [Path(info["runtime_manifest"])] if info.get("runtime_manifest") else []
    for name in ("meta_openxr_simulator.json", "meta_openxr_simulator_64.json"):
        candidates.extend(sorted(install_root.rglob(name)))
    for manifest in candidates:
        if manifest.is_file():
            runtime = json.loads(manifest.read_text(encoding="utf-8-sig"))["runtime"]
            if (manifest.parent / runtime["library_path"]).is_file():
                return frontend, manifest
    raise RuntimeError(f"No usable Meta XR Simulator runtime DLL and manifest under {install_root}; checked {candidates}.")


@contextmanager
def registered_runtime(manifest: Path):
    # Windows' OpenXR loader ignores XR_RUNTIME_JSON in elevated processes.
    # Use the machine setting on a disposable CI runner and restore it on exit.
    import winreg

    with winreg.CreateKeyEx(
        winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Khronos\OpenXR\1", 0,
        winreg.KEY_QUERY_VALUE | winreg.KEY_SET_VALUE | winreg.KEY_WOW64_64KEY,
    ) as key:
        try:
            previous = winreg.QueryValueEx(key, "ActiveRuntime")
        except FileNotFoundError:
            previous = None
        winreg.SetValueEx(key, "ActiveRuntime", 0, winreg.REG_SZ, str(manifest))
        try:
            yield
        finally:
            if previous is None:
                winreg.DeleteValue(key, "ActiveRuntime")
            else:
                value, kind = previous
                winreg.SetValueEx(key, "ActiveRuntime", 0, kind, value)


def run(player: Path, installation: Path, evidence: Path, register_runtime: bool) -> None:
    if sys.platform != "win32":
        raise RuntimeError("This driver requires an interactive Windows desktop.")
    if not register_runtime and ctypes.windll.shell32.IsUserAnAdmin():
        raise RuntimeError("Run the dedicated CI agent without elevation so OpenXR honors the process runtime manifest.")
    if not player.is_file():
        raise RuntimeError(f"The Unity Windows OpenXR player is missing: {player}")
    frontend, manifest = simulator_paths(json.loads(installation.read_text(encoding="utf-8-sig")))
    print(f"Meta XR Simulator frontend: {frontend}; OpenXR manifest: {manifest}", flush=True)

    evidence.mkdir(parents=True, exist_ok=True)
    log_path = evidence / "unity-player.log"
    run_id = uuid.uuid4().hex
    env = dict(os.environ, XR_RUNTIME_JSON=str(manifest), XR_LOADER_DEBUG="all")
    arguments = [str(player), "-force-d3d12", "-immUrpXrSmoke", "-immUrpXrSimulatorSmoke",
                 "-immUrpXrRunId", run_id, "-immUrpXrCapturePath", str(evidence / "mirror.png"),
                 "-logFile", str(log_path)]
    deadline = time.monotonic() + 180
    registration = registered_runtime(manifest) if register_runtime else nullcontext()
    with (
        registration,
        (evidence / "simulator-frontend.log").open("wb") as frontend_log,
        (evidence / "openxr-loader.log").open("wb") as loader_log,
    ):
        simulator = subprocess.Popen([str(frontend)], cwd=frontend.parent, env=env,
                                     stdout=frontend_log, stderr=subprocess.STDOUT)
        try:
            unity = subprocess.Popen(arguments, cwd=player.parent, env=env,
                                     stdout=loader_log, stderr=subprocess.STDOUT)
            try:
                pulses = 0
                while unity.poll() is None:
                    if time.monotonic() >= deadline:
                        raise RuntimeError("Unity OpenXR smoke timed out.")
                    log = read_log(log_path)
                    if has_marker(log, run_id, "READY simulator head motion.") and not has_marker(log, run_id, "OBSERVED simulator head motion."):
                        if not RUNTIME_NAME.search(log):
                            raise RuntimeError("Unity did not confirm it is connected to Meta XR Simulator.")
                        if pulses >= 8:
                            raise RuntimeError("Simulator yaw input did not reach the Unity stereo camera.")
                        if simulator.poll() is not None:
                            raise RuntimeError(f"Meta XR Simulator frontend exited with code {simulator.returncode}.")
                        turn_head(simulator.pid)
                        pulses += 1
                        time.sleep(0.5)
                    else:
                        time.sleep(0.2)
                if unity.returncode != 0:
                    raise RuntimeError(f"Unity OpenXR smoke exited with code {unity.returncode}. See {log_path}.")
                verify_evidence(read_log(log_path), evidence, run_id)
            finally:
                stop_process(unity)
                if os.environ.get("APPDATA"):
                    collect_runtime_logs(Path(os.environ["APPDATA"]), evidence, unity.pid)
        finally:
            stop_process(simulator)
    print(f"Windows D3D12 Meta XR Simulator smoke passed. Evidence: {evidence}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--player", type=Path, required=True)
    parser.add_argument("--installation", type=Path, required=True, help="JSON from metavr tools info xrsim.")
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--register-runtime", action="store_true",
                        help="Temporarily set the system OpenXR runtime on a disposable CI runner.")
    args = parser.parse_args()
    try:
        run(args.player.resolve(), args.installation.resolve(), args.evidence.resolve(), args.register_runtime)
    except (RuntimeError, OSError, KeyError, ValueError) as error:
        print(error, file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
