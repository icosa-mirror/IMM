"""Exercise the Windows XR simulator result contract without a GPU."""

import json
import sys
import tempfile
import unittest
from contextlib import nullcontext
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

from run_windows_openxr_simulator import (
    MARKER,
    PASS_MARKERS,
    collect_runtime_logs,
    registered_runtime,
    simulator_paths,
    verify_evidence,
)


class SimulatorEvidenceTests(unittest.TestCase):
    def test_copies_only_the_test_players_runtime_log(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            appdata = root / "appdata"
            evidence = root / "evidence"
            evidence.mkdir()
            logs = appdata / "MetaXR" / "MetaXrSimulator" / "logs"
            logs.mkdir(parents=True)
            (logs / "meta_xrsim_2026-12-11_451.log").write_text("test player")
            (logs / "meta_xrsim_2026-12-11_452.log").write_text("another application")
            collect_runtime_logs(appdata, evidence, 451)
            copies = list((evidence / "meta-runtime-logs").iterdir())
            self.assertEqual(["meta_xrsim_2026-12-11_451.log"], [copy.name for copy in copies])
            self.assertEqual("test player", copies[0].read_text())

    def test_restores_registry_value_on_failure(self):
        def query_value(key, name):
            if name not in key:
                raise FileNotFoundError(name)
            return key[name]

        api = SimpleNamespace(
            HKEY_LOCAL_MACHINE=object(), KEY_QUERY_VALUE=1, KEY_SET_VALUE=2, KEY_WOW64_64KEY=256,
            REG_SZ=1, CreateKeyEx=lambda *_: nullcontext(values), QueryValueEx=query_value,
            SetValueEx=lambda key, name, _, kind, value: key.__setitem__(name, (value, kind)),
            DeleteValue=lambda key, name: key.pop(name),
        )
        for previous in ({}, {"ActiveRuntime": ("old.json", 1)}):
            with self.subTest(previous=previous), patch.dict(sys.modules, {"winreg": api}):
                values = previous.copy()
                with self.assertRaisesRegex(RuntimeError, "player failed"):
                    with registered_runtime(Path("simulator.json")):
                        self.assertEqual(("simulator.json", 1), values["ActiveRuntime"])
                        raise RuntimeError("player failed")
                self.assertEqual(previous, values)

    def test_resolves_windows_manifest_when_metavr_only_reports_install_path(self):
        with tempfile.TemporaryDirectory() as temp:
            install = Path(temp).resolve()
            version = install / "v207.1"
            version.mkdir()
            frontend = version / "MetaXRSimulator.exe"
            frontend.touch()
            manifest = version / "meta_openxr_simulator_64.json"
            manifest.write_text(json.dumps({"runtime": {"library_path": "libopenxr.dll"}}))
            info = {"install_path": str(install), "runtime_manifest": None}
            with self.assertRaisesRegex(RuntimeError, "No usable Meta XR Simulator runtime DLL"):
                simulator_paths(info)
            (version / "libopenxr.dll").touch()
            self.assertEqual((frontend, manifest), simulator_paths(info))

    def test_requires_the_runtime_rendering_markers_and_both_eye_captures(self):
        run_id = "example-run"
        log = "[XR] [Info] Runtime Name: Meta XR Simulator\n" + "\n".join(
            f"{MARKER} {marker} run={run_id}" for marker in PASS_MARKERS
        )
        with tempfile.TemporaryDirectory() as temp:
            evidence = Path(temp)
            eyes = evidence / f"imm-urp-xr-{run_id}"
            eyes.mkdir()
            (evidence / "mirror.png").write_bytes(b"capture")
            for name in [*(f"depth-{phase}" for phase in range(7)), "motion-before", "motion-after"]:
                for eye in range(2):
                    (eyes / f"{name}-eye-{eye}.png").write_bytes(b"capture")

            verify_evidence(log, evidence, run_id)
            with self.assertRaisesRegex(RuntimeError, "Meta XR Simulator"):
                verify_evidence(log.replace("Meta XR Simulator", "SteamVR"), evidence, run_id)
            with self.assertRaisesRegex(RuntimeError, "simulator head turn"):
                verify_evidence(log.replace(PASS_MARKERS[3], "still waiting"), evidence, run_id)
            with self.assertRaisesRegex(RuntimeError, "Missing XR smoke evidence"):
                verify_evidence(log.replace(f"run={run_id}", "run=another-run"), evidence, run_id)
            (eyes / "motion-after-eye-1.png").unlink()
            with self.assertRaisesRegex(RuntimeError, "motion-after-eye-1.png"):
                verify_evidence(log, evidence, run_id)
