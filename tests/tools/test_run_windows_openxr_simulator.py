"""Exercise the Windows XR simulator result contract without a GPU."""

import json
import tempfile
import unittest
from pathlib import Path

from run_windows_openxr_simulator import MARKER, PASS_MARKERS, simulator_paths, verify_evidence


class SimulatorEvidenceTests(unittest.TestCase):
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
