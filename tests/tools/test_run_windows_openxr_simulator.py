"""Exercise the Windows XR simulator result contract without a GPU."""

import tempfile
import unittest
from pathlib import Path

from run_windows_openxr_simulator import MARKER, PASS_MARKERS, verify_evidence


class SimulatorEvidenceTests(unittest.TestCase):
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
