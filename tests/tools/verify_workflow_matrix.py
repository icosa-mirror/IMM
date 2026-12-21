#!/usr/bin/env python3
"""Verify that GitHub workflow jobs match the automated testing matrix."""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path


REQUIRED_JOBS = {
    ".github/workflows/build.yml": {
        "build-windows": ["Verify desktop converter form contract", "Upload desktop converter form evidence", "Package and validate portable converter archive", "Upload portable converter archive and validation evidence", "Verify standalone converter command-line contract", "Upload standalone converter command-line evidence", "Verify static paint playback keys and versioned key ABI", "Upload Windows paint playback key evidence", "Verify authoring cancellation and invalid references", "Upload Windows native authoring regression evidence", "Verify D3D11 structured buffer ownership", "Upload Windows D3D11 ownership evidence", "Verify uploaded unpublished replacement unload and recovery", "Upload Windows GPU-prepared unload evidence", "Verify canonical property publication and rendered effects", "Upload Windows property edit evidence", "Stage Windows Unity plugin debug symbols", "Upload Unity plugin debug symbols", "Validate D3D12 submission and GPU readback", "Upload D3D12 submission evidence", "Verify IMM content baseline", "Record Windows DirectX render metrics", "Compare Windows Vulkan render metrics against committed DirectX baseline", "Write Windows DirectX render report", "Write Windows viewer artifact manifest", "Collect Windows viewer artifact summary"],
        "build-android": ["Write Android viewer artifact manifest", "Collect Android viewer artifact summary"],
        "build-macos": ["Smoke macOS Metal standalone viewer", "Validate macOS Metal standalone audio", "Record macOS Metal render metrics", "Write macOS Metal render report", "Write macOS viewer artifact manifest", "Collect macOS viewer artifact summary"],
        "build-ios": ["Link-check iOS Unity plugin", "Verify iOS Unity audio pipeline contract"],
        "package-unity-plugins": ["Verify stroke reader Unity package layout", "Verify Unity package import harness", "Write ImmUnity package manifest", "Collect ImmUnity package summary"],
        "package-godot-extension": ["Verify Godot addon package layout", "Verify Godot package import harness", "Write Godot addon package manifest", "Collect Godot addon package summary"],
        "release": ["Verify release matrix status", "Verify downloaded release assets", "Write release matrix audit report", "Generate release IMM baseline actual", "Write release baseline drift report", "Verify release IMM baseline", "Write release validation manifest", "Collect release artifact summary", "Create GitHub release"],
    },
    ".github/workflows/ci-core.yml": {
        "baseline-content": ["Verify sample1 IMM baseline", "Write baseline drift report", "Write CI manifest", "Collect artifact summary"],
        "package-source-layout": ["Verify Unity stroke reader package source", "Verify Unity source import harness", "Verify Godot addon source manifest", "Verify Godot source import harness", "Collect artifact summary"],
        "matrix-status": ["Verify matrix status coverage", "Verify workflow matrix wiring", "Write matrix audit report", "Run CI tool self-tests", "Write CI manifest", "Collect artifact summary"],
        "godot-local-verifier": ["Run Godot local verifier", "Write CI manifest", "Collect artifact summary"],
        "core-evidence-report": ["Download core artifacts", "Verify core matrix evidence", "Upload core evidence report"],
    },
    ".github/workflows/ci-ios.yml": {
        "standalone-ios-metal": ["Prepare standalone iOS artifact directory", "Configure standalone iOS Simulator application", "Compile standalone iOS application without signing", "Boot deterministic iOS Simulator for standalone viewer", "Run standalone iOS Metal visual and lifecycle validation", "Compare standalone iOS Metal render evidence", "Write standalone iOS Metal render report", "Package standalone iOS arm64 release input after visual validation", "Write standalone iOS Metal visual manifest", "Collect standalone iOS Metal evidence", "Upload standalone iOS Metal evidence", "Enforce standalone iOS Metal result"],
        "unity-ios-simulator-native": ["Build iOS Simulator native libraries", "Upload same-commit Simulator libraries"],
        "unity-ios-export": ["Download same-commit Simulator libraries", "Export Unity iOS Metal Simulator Xcode project", "Verify generated Unity iOS Simulator project contract", "Archive Unity iOS Xcode projects", "Upload Unity iOS Xcode projects"],
        "unity-ios-player-build": ["Download Unity iOS Xcode projects", "Restore Unity iOS Xcode projects", "Verify Simulator architecture", "Compile generated Unity iOS Simulator application", "Boot deterministic iOS Simulator", "Run Unity iOS Metal visual smokes", "Record Unity iOS Metal render metrics", "Classify Unity iOS Metal evidence", "Write Unity iOS Metal render reports", "Write Unity iOS Metal visual manifest", "Collect compact diagnostic summary", "Upload compact Unity iOS diagnostics"],
        "godot-ios-package": ["Restore Godot iOS native build cache", "Build Godot iOS static GDExtension", "Save Godot iOS native build cache", "Download Godot and iOS export templates", "Export ordinary Godot sample to iOS Xcode project", "Compile exported Godot iOS application without signing", "Package Godot iOS application for Firebase Test Lab", "Check Firebase Test Lab configuration", "Authenticate to Google Cloud", "Set up gcloud", "Run ordinary Godot iOS sample on Firebase Test Lab", "Record Godot iOS Metal render metrics", "Classify Godot iOS Metal evidence", "Write Godot iOS Metal render reports", "Write Godot iOS package manifest", "Write Godot iOS Metal visual manifest", "Collect Godot iOS diagnostics", "Upload Godot iOS diagnostics"],
    },
    ".github/workflows/ci-device.yml": {
        "android-standalone-gles": ["Check Firebase Test Lab configuration", "Build Android GLES APKs", "Run Android GLES smoke in Firebase Test Lab", "Record Android GLES screenshot metrics", "Write Android GLES screenshot report", "Classify Android GLES result", "Write CI manifest", "Collect artifact summary"],
        "android-standalone-vulkan": ["Check Firebase Test Lab configuration", "Build Android Vulkan APKs", "Run Android Vulkan smoke in Firebase Test Lab", "Record Android Vulkan screenshot metrics", "Write Android Vulkan screenshot report", "Classify Android Vulkan result", "Write CI manifest", "Collect artifact summary"],
        "android-openxr-probe": ["Preflight Quest OpenXR device", "Run Android OpenXR probe smoke", "Verify OpenXR log contract", "Write CI manifest", "Collect artifact summary"],
        "android-godot-vulkan": ["Check Firebase Test Lab configuration", "Build Android Godot APK", "Run Android Godot Vulkan smoke in Firebase Test Lab", "Record Android Godot Vulkan screenshot metrics", "Write Android Godot Vulkan screenshot report", "Classify Android Godot Vulkan result", "Write CI manifest", "Collect artifact summary"],
        "android-quest-vr": ["Preflight Quest VR device", "Run Quest VR app smoke", "Verify Quest VR log contract", "Write CI manifest", "Collect artifact summary"],
        "ios-device-smoke": ["Preflight iOS device runner", "Verify iOS package target", "Write CI manifest", "Collect artifact summary"],
        "device-evidence-report": ["Download device artifacts", "Verify device matrix evidence", "Upload device evidence report"],
    },
    ".github/workflows/ci-engine.yml": {
        "unity-windows-native-plugin-build": ["Download same-commit Unity native plugin build artifact", "Stage same-commit Unity native plugin", "Verify Unity native plugin exports", "Upload same-commit Unity native plugin"],
        "unity-package-import": ["Verify Unity package import harness", "Preflight Unity runner", "Run Unity batchmode package import tests", "Verify Unity XR matrix regression tests ran", "Write CI manifest", "Collect artifact summary"],
        "unity-macos-metal-composition": ["Download same-commit macOS Unity package", "Stage same-commit macOS Unity native plugin", "Download same-commit macOS reader native plugin", "Sign same-commit macOS reader native plugin", "Preflight Unity macOS Metal runner", "Build Unity macOS Metal smoke player and run project Play-button smoke", "Run native Unity converter and paint round-trip tests", "Verify native Unity converter and paint round-trip tests ran", "Confirm Unity project Play-button smoke capture", "Record Unity project Play-button render metrics", "Write Unity project Play-button render report", "Run Unity macOS Metal visual smokes", "Classify Unity macOS Metal visual smokes", "Record Unity macOS Metal render metrics", "Classify Unity macOS Metal evidence", "Write Unity macOS Metal render reports", "Verify Unity macOS Metal log contract", "Write CI manifest", "Collect artifact summary", "Upload Unity macOS Metal artifacts"],
        "unity-ios-export": ["Download same-commit Unity package", "Download same-commit Stroke Reader package", "Stage same-commit iOS native libraries", "Prepare Unity iOS artifact directory", "Export Unity iOS Metal Xcode project", "Verify generated Unity iOS project contract", "Archive Unity iOS Xcode projects", "Upload Unity iOS Xcode projects"],
        "unity-ios-player-build": ["Download Unity iOS Xcode projects", "Restore Unity iOS Xcode projects", "Compile generated Unity iOS application without signing", "Write Unity iOS application-build manifest", "Collect Unity iOS application-build summary", "Upload Unity iOS player-build artifacts"],
        "unity-windows-directx-player-build": ["Download same-commit Unity native plugin", "Preflight Unity DirectX runner", "Build Unity DirectX smoke player", "Write CI manifest", "Collect artifact summary", "Upload Unity DirectX smoke player", "Upload Unity DirectX build artifacts"],
        "unity-windows-directx-composition": ["Preflight Unity DirectX runner", "Run Unity DirectX composition smoke", "Compare Unity DirectX render metrics against committed DirectX baseline", "Classify Unity DirectX visual evidence", "Write Unity DirectX composition report", "Verify Unity DirectX composition log contract", "Write CI manifest", "Collect artifact summary"],
        "unity-windows-vulkan-player-build": ["Download same-commit Unity native plugin", "Preflight Unity Vulkan runner", "Build Unity Vulkan smoke player", "Write CI manifest", "Collect artifact summary", "Upload Unity Vulkan smoke player", "Upload Unity Vulkan build artifacts"],
        "unity-windows-vulkan-synthetic-stereo": ["Install Mesa lavapipe", "Configure Mesa lavapipe Vulkan ICD", "Preflight hosted Unity Vulkan stereo runner", "Run Unity Vulkan synthetic stereo smoke", "Classify Unity Vulkan synthetic stereo runtime", "Split and verify stereo visual evidence", "Verify Unity Vulkan synthetic stereo log contract", "Classify Unity Vulkan synthetic stereo evidence", "Stage Unity Vulkan synthetic stereo capture evidence", "Write CI manifest", "Collect artifact summary", "Upload Unity Vulkan synthetic stereo artifacts"],
        "unity-windows-vulkan-ordered-overlay": ["Preflight Unity Vulkan runner", "Run Unity Vulkan ordered overlay smoke", "Classify Unity Vulkan ordered overlay status", "Record Unity Vulkan ordered overlay metrics", "Classify Unity Vulkan ordered overlay visual evidence", "Write Unity Vulkan ordered overlay report", "Stage Unity Vulkan ordered overlay capture evidence", "Verify Unity Vulkan ordered overlay log contract", "Verify Unity Vulkan ordered overlay native render contract", "Write CI manifest", "Collect artifact summary"],
        "unity-windows-vulkan-full-depth": ["Preflight Unity Vulkan runner", "Run Unity Vulkan full depth smoke", "Classify Unity Vulkan full depth status", "Record Unity Vulkan full depth metrics", "Classify Unity Vulkan full depth visual evidence", "Write Unity Vulkan full depth report", "Stage Unity Vulkan full depth capture evidence", "Verify Unity Vulkan full depth log contract", "Verify Unity Vulkan full depth native render contract", "Write CI manifest", "Collect artifact summary"],
        "unity-android-quest-player-build": ["Download same-commit Android Unity native plugin", "Stage same-commit Android Unity native plugin", "Prepare Unity Android OpenXR Quest project", "Build Unity Android OpenXR Quest Vulkan player", "Inject same-commit plugin into Unity Android OpenXR Quest shell APK", "Verify Unity Android OpenXR Quest APK contract", "Upload Unity Quest player"],
        "unity-windows-openxr-vr": ["Download same-commit URP OpenXR player", "Preflight Unity OpenXR VR runner", "Run Unity OpenXR VR smoke", "Record Unity OpenXR VR metrics", "Write Unity OpenXR VR render report", "Verify Unity OpenXR VR log contract", "Write CI manifest", "Collect artifact summary"],
        "unity-android-openxr-quest-vr": ["Download same-commit Unity Quest APK", "Preflight Unity Quest runner", "Run Unity Quest URP hardware smoke", "Verify Unity Quest URP log contract", "Write CI manifest", "Collect artifact summary", "Upload Unity Quest URP hardware evidence"],
        "godot-package-import": ["Run Godot local verifier", "Verify Godot package import harness", "Write CI manifest", "Collect artifact summary"],
        "engine-evidence-report": ["Download engine artifacts", "Verify engine matrix evidence", "Write engine visual evidence report", "Upload engine visual evidence"],
    },
    ".github/workflows/ci-gpu.yml": {
        "windows-standalone-directx": ["Download Windows viewer build artifact", "Stage Windows viewer build artifact", "Preflight DirectX runner", "Capture DirectX sample1", "Compare DirectX render metrics against committed DirectX baseline", "Write DirectX render report", "Write CI manifest", "Collect artifact summary"],
        "windows-standalone-vulkan": ["Set up MSYS2 Vulkan tools", "Install pinned Mesa lavapipe", "Configure Mesa lavapipe Vulkan ICD", "Preflight GPU runner", "Run Vulkan smoke against baseline", "Compare Vulkan render metrics against committed DirectX baseline", "Stage Vulkan capture evidence", "Write Vulkan render report", "Write CI manifest", "Collect artifact summary"],
        "windows-standalone-opengl": ["Download Windows viewer build artifact", "Stage Windows viewer build artifact", "Install Mesa llvmpipe OpenGL", "Configure Mesa llvmpipe OpenGL", "Preflight OpenGL runner", "Capture OpenGL sample1", "Compare OpenGL render metrics against committed DirectX baseline", "Write OpenGL render report", "Write CI manifest", "Collect artifact summary"],
        "windows-standalone-openxr-vr": ["Download Windows viewer build artifact", "Stage Windows viewer build artifact", "Preflight Windows OpenXR VR runner", "Run Windows OpenXR VR smoke", "Verify Windows OpenXR VR log contract", "Write CI manifest", "Collect artifact summary"],
        "windows-standalone-opengl-vr": ["Download Windows viewer build artifact", "Stage Windows viewer build artifact", "Preflight Windows OpenGL VR runner", "Run Windows OpenGL VR smoke", "Verify Windows OpenGL VR log contract", "Write CI manifest", "Collect artifact summary"],
        "windows-godot-vulkan": ["Download Windows viewer build artifact", "Stage Windows viewer build artifact", "Download Windows Godot extension build artifact", "Stage Windows Godot extension build artifact", "Set up MSYS2 Vulkan tools", "Install pinned Mesa lavapipe", "Configure Mesa lavapipe Vulkan ICD", "Preflight Godot Vulkan runner", "Run Godot Vulkan render-only baseline smoke", "Run Godot Vulkan visual baseline smoke", "Record Godot Vulkan full depth metrics", "Run Godot Vulkan ordered overlay smoke", "Record Godot Vulkan ordered overlay metrics", "Classify Windows Godot Vulkan evidence", "Write Godot Vulkan render report", "Write Godot Vulkan render baseline report", "Write Godot Vulkan ordered overlay report", "Write Godot Vulkan ordered overlay baseline report", "Write CI manifest", "Collect artifact summary"],
        "windows-godot-openxr-vr": ["Download Windows Godot extension build artifact", "Stage Windows Godot extension build artifact", "Preflight Godot OpenXR VR runner", "Run Godot OpenXR VR smoke", "Verify Godot OpenXR VR log contract", "Write CI manifest", "Collect artifact summary"],
        "macos-standalone-metal": ["Download macOS viewer build artifact", "Retain the actual macOS render runner preflight", "Verify macOS Metal build artifact", "Record macOS Metal render metrics", "Write macOS Metal render report", "Write CI manifest", "Collect artifact summary"],
        "macos-godot-metal": ["Preflight Godot Metal runner", "Download macOS Godot extension build artifact", "Stage macOS Godot extension build artifact", "Run Godot Metal visual smoke", "Verify Godot Metal audio pipeline", "Record Godot Metal render metrics", "Classify Godot Metal visual evidence", "Write Godot Metal render report", "Write Godot Metal composition report", "Write CI manifest", "Collect artifact summary"],
        "gpu-evidence-report": ["Download GPU artifacts", "Verify GPU matrix evidence", "Upload GPU evidence report"],
    },
    ".github/workflows/web-pages.yml": {
        "build": ["Build Wasm decoder", "Run playback tests", "Run browser smoke test", "Build Pages bundle", "Verify Pages bundle layout", "Upload Pages artifact"],
        "verify": ["Download decoder artifact", "Run extended browser verification", "Write WebAssembly player render report", "Write WebAssembly player CI manifest", "Collect WebAssembly player evidence", "Upload WebAssembly player validation evidence", "Upload failed browser evidence"],
        "verify-firefox": ["Install Playwright Firefox and system dependencies", "Download decoder artifact", "Run Firefox browser verification", "Upload failed Firefox evidence"],
    },
    ".github/workflows/ci-engine-android.yml": {
        "unity-android-player-build": ["Download same-commit Android Unity native plugin", "Stage same-commit Android Unity native plugin", "Prepare clean non-XR Unity Android project", "Preflight Unity Android Vulkan runner", "Build Unity Android Vulkan smoke player", "Verify Unity Android APK is non-XR", "Upload Android player build evidence"],
        "unity-android-device-validation": ["Download same-commit Android player", "Check Firebase Test Lab configuration", "Verify Firebase Adreno device target", "Run Unity Android Vulkan smoke in Firebase Test Lab", "Validate Unity Android Vulkan URP in Firebase Test Lab", "Verify unity-android-vulkan/urp rendered-frame evidence", "Upload Android device evidence", "Require Android runtime producer acceptance"],
        "unity-android-vulkan": ["Download Android build and device evidence", "Require Android build and device validation success", "Record Unity Android Vulkan visual metrics", "Write Unity Android Vulkan screenshot report", "Classify Unity Android Vulkan result", "Write CI manifest", "Collect artifact summary", "Upload Unity Android Vulkan artifacts"],
    },
}

REQUIRED_RUNS_ON = {
    ".github/workflows/ci-ios.yml": {
        "standalone-ios-metal": {"macos-15"},
        "unity-ios-simulator-native": {"macos-15"},
        "unity-ios-export": {"ubuntu-latest"},
        "unity-ios-player-build": {"macos-15"},
        "godot-ios-package": {"macos-26"},
    },
    ".github/workflows/ci-device.yml": {
        "android-standalone-gles": {"ubuntu-latest"},
        "android-standalone-vulkan": {"ubuntu-latest"},
        "android-openxr-probe": {"self-hosted", "quest", "openxr"},
        "android-godot-vulkan": {"ubuntu-latest"},
        "android-quest-vr": {"self-hosted", "quest", "vr"},
        "ios-device-smoke": {"macos-15"},
    },
    ".github/workflows/ci-engine.yml": {
        "unity-windows-native-plugin-build": {"windows-latest"},
        "unity-package-import": {"ubuntu-latest"},
        "unity-macos-metal-composition": {"macos-15"},
        "unity-ios-export": {"ubuntu-latest"},
        "unity-ios-player-build": {"macos-15"},
        "unity-windows-directx-player-build": {"ubuntu-latest"},
        "unity-windows-directx-composition": {"windows-latest"},
        "unity-windows-vulkan-player-build": {"ubuntu-latest"},
        "unity-windows-vulkan-synthetic-stereo": {"windows-latest"},
        "unity-windows-vulkan-ordered-overlay": {"self-hosted", "windows"},
        "unity-windows-vulkan-full-depth": {"self-hosted", "windows"},
        "unity-windows-openxr-vr": {"self-hosted", "windows", "unity", "vr"},
        "unity-android-openxr-quest-vr": {"self-hosted", "quest", "openxr"},
    },
    ".github/workflows/ci-gpu.yml": {
        "windows-standalone-directx": {"windows-latest"},
        "windows-standalone-vulkan": {"windows-latest"},
        "windows-standalone-opengl": {"windows-latest"},
        "windows-standalone-openxr-vr": {"self-hosted", "windows", "gpu", "vr", "openxr"},
        "windows-standalone-opengl-vr": {"self-hosted", "windows", "gpu", "vr", "opengl"},
        "windows-godot-vulkan": {"windows-latest"},
        "windows-godot-openxr-vr": {"self-hosted", "windows", "gpu", "godot", "vr", "openxr"},
        "macos-standalone-metal": {"ubuntu-latest"},
        "macos-godot-metal": {"macos-15"},
    },
    ".github/workflows/ci-engine-android.yml": {
        "unity-android-player-build": {"ubuntu-latest"},
        "unity-android-device-validation": {"ubuntu-latest"},
        "unity-android-vulkan": {"ubuntu-latest"},
    },
}
REQUIRED_JOB_TIMEOUTS = {
    ".github/workflows/ci-ios.yml": {
        "standalone-ios-metal",
        "unity-ios-simulator-native",
        "unity-ios-export",
        "unity-ios-player-build",
        "godot-ios-package",
    },
    ".github/workflows/ci-core.yml": {
        "baseline-content",
        "package-source-layout",
        "matrix-status",
        "godot-local-verifier",
        "core-evidence-report",
    },
    ".github/workflows/ci-device.yml": {
        "android-standalone-gles",
        "android-standalone-vulkan",
        "android-openxr-probe",
        "android-godot-vulkan",
        "android-quest-vr",
        "ios-device-smoke",
        "device-evidence-report",
    },
    ".github/workflows/ci-engine.yml": {
        "unity-windows-native-plugin-build",
        "unity-package-import",
        "unity-macos-metal-composition",
        "unity-ios-export",
        "unity-ios-player-build",
        "unity-windows-directx-player-build",
        "unity-windows-directx-composition",
        "unity-windows-vulkan-player-build",
        "unity-windows-vulkan-synthetic-stereo",
        "unity-windows-vulkan-ordered-overlay",
        "unity-windows-vulkan-full-depth",
        "unity-windows-openxr-vr",
        "unity-android-openxr-quest-vr",
        "godot-package-import",
        "engine-evidence-report",
    },
    ".github/workflows/ci-gpu.yml": {
        "windows-standalone-directx",
        "windows-standalone-vulkan",
        "windows-standalone-opengl",
        "windows-standalone-openxr-vr",
        "windows-standalone-opengl-vr",
        "windows-godot-vulkan",
        "windows-godot-openxr-vr",
        "macos-standalone-metal",
        "macos-godot-metal",
        "gpu-evidence-report",
    },
    ".github/workflows/ci-engine-android.yml": {
        "unity-android-player-build", "unity-android-device-validation", "unity-android-vulkan",
    },
}
REQUIRED_STEP_TIMEOUTS = {
    ".github/workflows/ci-ios.yml": {
        "godot-ios-package": {"Run ordinary Godot iOS sample on Firebase Test Lab"},
    },
    ".github/workflows/ci-device.yml": {
        "android-standalone-gles": {"Run Android GLES smoke in Firebase Test Lab"},
        "android-standalone-vulkan": {"Run Android Vulkan smoke in Firebase Test Lab"},
        "android-openxr-probe": {"Run Android OpenXR probe smoke"},
        "android-godot-vulkan": {"Run Android Godot Vulkan smoke in Firebase Test Lab"},
        "android-quest-vr": {"Run Quest VR app smoke"},
    },
    ".github/workflows/ci-engine.yml": {
        "unity-package-import": {"Run Unity batchmode package import tests"},
        "unity-macos-metal-composition": {"Build Unity macOS Metal smoke player and run project Play-button smoke", "Run native Unity converter and paint round-trip tests", "Run Unity macOS Metal visual smokes"},
        "unity-windows-directx-composition": {"Run Unity DirectX composition smoke"},
        "unity-windows-vulkan-ordered-overlay": {"Run Unity Vulkan ordered overlay smoke"},
        "unity-windows-vulkan-full-depth": {"Run Unity Vulkan full depth smoke"},
        "unity-windows-vulkan-synthetic-stereo": {"Run Unity Vulkan synthetic stereo smoke"},
        "unity-windows-openxr-vr": {"Run Unity OpenXR VR smoke"},
        "unity-android-openxr-quest-vr": {"Run Unity Quest URP hardware smoke"},
    },
    ".github/workflows/ci-gpu.yml": {
        "windows-standalone-directx": {"Capture DirectX sample1"},
        "windows-standalone-vulkan": {"Run Vulkan smoke against baseline"},
        "windows-standalone-opengl": {"Capture OpenGL sample1"},
        "windows-standalone-openxr-vr": {"Run Windows OpenXR VR smoke"},
        "windows-standalone-opengl-vr": {"Run Windows OpenGL VR smoke"},
        "windows-godot-vulkan": {"Run Godot Vulkan visual baseline smoke"},
        "windows-godot-openxr-vr": {"Run Godot OpenXR VR smoke"},
        "macos-standalone-metal": {"Verify macOS Metal build artifact"},
        "macos-godot-metal": {"Run Godot Metal visual smoke"},
    },
}
REQUIRED_ALWAYS_STEPS = {
    ".github/workflows/ci-ios.yml": {
        "godot-ios-package": {
            "Record Godot iOS Metal render metrics",
            "Classify Godot iOS Metal evidence",
            "Write Godot iOS Metal render reports",
            "Write Godot iOS package manifest",
            "Write Godot iOS Metal visual manifest",
            "Collect Godot iOS diagnostics",
        },
    },
    ".github/workflows/ci-engine.yml": {
        "unity-macos-metal-composition": {
            "Verify native Unity converter and paint round-trip tests ran",
            "Classify Unity macOS Metal visual smokes",
            "Record Unity macOS Metal render metrics",
            "Classify Unity macOS Metal evidence",
            "Verify Unity macOS Metal log contract",
        },
        "unity-windows-directx-composition": {
            "Compare Unity DirectX render metrics against committed DirectX baseline",
            "Classify Unity DirectX visual evidence",
            "Verify Unity DirectX composition log contract",
        },
        "unity-windows-vulkan-synthetic-stereo": {
            "Classify Unity Vulkan synthetic stereo runtime",
            "Split and verify stereo visual evidence",
            "Verify Unity Vulkan synthetic stereo log contract",
            "Classify Unity Vulkan synthetic stereo evidence",
        },
        "unity-windows-vulkan-ordered-overlay": {
            "Record Unity Vulkan ordered overlay metrics",
            "Classify Unity Vulkan ordered overlay visual evidence",
            "Write Unity Vulkan ordered overlay report",
        },
        "unity-windows-vulkan-full-depth": {
            "Record Unity Vulkan full depth metrics",
            "Classify Unity Vulkan full depth visual evidence",
            "Write Unity Vulkan full depth report",
        },
    },
    ".github/workflows/ci-device.yml": {
        "android-standalone-gles": {
            "Record Android GLES screenshot metrics",
            "Write Android GLES screenshot report",
            "Classify Android GLES result",
        },
        "android-standalone-vulkan": {
            "Record Android Vulkan screenshot metrics",
            "Write Android Vulkan screenshot report",
            "Classify Android Vulkan result",
        },
        "android-godot-vulkan": {
            "Record Android Godot Vulkan screenshot metrics",
            "Write Android Godot Vulkan screenshot report",
            "Classify Android Godot Vulkan result",
        },
    },
    ".github/workflows/ci-gpu.yml": {
        "windows-godot-vulkan": {
            "Record Godot Vulkan full depth metrics",
            "Run Godot Vulkan ordered overlay smoke",
            "Classify Windows Godot Vulkan evidence",
        },
        "macos-godot-metal": {
            "Record Godot Metal render metrics",
            "Classify Godot Metal visual evidence",
        },
    },
    ".github/workflows/ci-engine-android.yml": {
        "unity-android-device-validation": {"Upload Android device evidence", "Require Android runtime producer acceptance"},
        "unity-android-vulkan": {"Require Android build and device validation success", "Record Unity Android Vulkan visual metrics", "Classify Unity Android Vulkan result", "Write CI manifest", "Collect artifact summary", "Upload Unity Android Vulkan artifacts"},
    },
}

REQUIRED_WORKFLOW_TRIGGERS = {
    ".github/workflows/ci-validation.yml": ["build.yml", "web-pages.yml", "ci-core.yml", "ci-device.yml", "ci-engine.yml", "ci-gpu.yml"],
}
GATED_VALIDATION_JOBS = ["device", "engine", "gpu"]
VALIDATION_JOB_LABELS = {
    "device": "device-ci",
    "engine": "engine-ci",
    "gpu": "gpu-ci",
}


def step_names(job: dict) -> set[str]:
    return {step.get("name", "") for step in job.get("steps", []) if isinstance(step, dict)}


def has_positive_timeout(value: object) -> bool:
    try:
        return int(str(value)) > 0
    except ValueError:
        return False


def steps_by_name(job: dict) -> dict[str, dict]:
    return {step.get("name", ""): step for step in job.get("steps", []) if isinstance(step, dict)}


def runs_on_labels(value: object) -> set[str]:
    if isinstance(value, str):
        return {value}
    if isinstance(value, list):
        return {str(item) for item in value}
    return set()


def load_workflow(path: Path) -> dict:
    """Load enough workflow structure for this verifier without external deps."""
    lines = path.read_text(encoding="utf-8").splitlines()
    jobs: dict[str, dict] = {}
    current_job: str | None = None
    current_step: dict | None = None
    in_steps = False

    for raw in lines:
        stripped = raw.strip()
        if not stripped or stripped.startswith("#"):
            continue

        indent = len(raw) - len(raw.lstrip(" "))
        if indent == 2 and stripped.endswith(":") and not stripped.startswith("-"):
            name = stripped[:-1]
            if name not in {"on", "env", "permissions", "defaults", "concurrency", "jobs"}:
                current_job = name
                jobs[current_job] = {"steps": [], "runs-on": None, "timeout-minutes": None}
                current_step = None
                in_steps = False
            continue

        if current_job is None:
            continue

        if indent == 4 and stripped.startswith("runs-on:"):
            value = stripped.split(":", 1)[1].strip()
            if value.startswith("[") and value.endswith("]"):
                jobs[current_job]["runs-on"] = [item.strip() for item in value[1:-1].split(",") if item.strip()]
            else:
                jobs[current_job]["runs-on"] = value
            continue

        if indent == 4 and stripped.startswith("timeout-minutes:"):
            jobs[current_job]["timeout-minutes"] = stripped.split(":", 1)[1].strip()
            continue

        if indent == 4 and stripped == "steps:":
            in_steps = True
            continue

        if in_steps and indent >= 4 and stripped.startswith("- name:"):
            current_step = {
                "name": stripped.split(":", 1)[1].strip().strip("'\""),
                "timeout-minutes": None,
                "if": None,
            }
            jobs[current_job]["steps"].append(current_step)
            continue

        if in_steps and current_step is not None and indent >= 8 and stripped.startswith("timeout-minutes:"):
            current_step["timeout-minutes"] = stripped.split(":", 1)[1].strip()
            continue

        if in_steps and current_step is not None and indent >= 8 and stripped.startswith("if:"):
            current_step["if"] = stripped.split(":", 1)[1].strip()

    return {"jobs": jobs}


def verify_manifest_status_arguments(path: Path, workflow_rel: str, errors: list[str]) -> None:
    lines = path.read_text(encoding="utf-8").splitlines()
    for index, line in enumerate(lines):
        if "tests/tools/write_ci_manifest.py" not in line and "tests\\tools\\write_ci_manifest.py" not in line:
            continue
        window = "\n".join(lines[index : min(index + 4, len(lines))])
        if "--status" not in window:
            errors.append(f"{workflow_rel}:{index + 1} write_ci_manifest.py invocation must pass --status")
        if "--failure-class" not in window and "--classification-json" not in window:
            errors.append(
                f"{workflow_rel}:{index + 1} write_ci_manifest.py invocation must pass "
                "--failure-class or --classification-json"
            )


def verify_reusable_workflow(path: Path, workflow_rel: str, errors: list[str]) -> None:
    text = path.read_text(encoding="utf-8")
    if "workflow_call:" not in text:
        errors.append(f"{workflow_rel} must be reusable through workflow_call")


def verify_consolidated_workflow(path: Path, workflow_rel: str, workflow_files: list[str], errors: list[str]) -> None:
    text = path.read_text(encoding="utf-8")
    required_tokens = [
        "workflow_dispatch:",
        "schedule:",
        "push:",
        "branches: ['**']",
        "pull_request:",
        "types: [opened, synchronize, reopened, labeled]",
    ]
    required_tokens.extend(f"uses: ./.github/workflows/{workflow_file}" for workflow_file in workflow_files)
    for token in required_tokens:
        if token not in text:
            errors.append(f"{workflow_rel} missing trigger/guard token: {token}")
    for job_name in GATED_VALIDATION_JOBS:
        match = re.search(rf"^  {re.escape(job_name)}:\n(?P<body>(?:    .*\n?)*)", text, re.MULTILINE)
        if not match:
            errors.append(f"{workflow_rel} missing gated validation job: {job_name}")
            continue
        job_block = match.group("body")
        for token in [
            "github.event_name == 'schedule'",
            "github.event_name == 'workflow_dispatch'",
            "inputs.mode == 'full'",
            "inputs.mode == 'hardware'",
            "inputs.mode == 'release'",
            "hardware: ${{ github.event_name == 'workflow_dispatch' && inputs.mode == 'hardware' }}",
            "evidence_scope: ${{ github.event_name == 'workflow_dispatch' && inputs.mode == 'hardware' && 'all-supported' || (((github.event_name == 'workflow_dispatch' && inputs.mode == 'release') || contains(github.event.head_commit.message, '[RELEASE]')) && 'release') || 'hosted' }}",
            "contains(github.event.head_commit.message, '[CI VALIDATION]')",
            "contains(github.event.head_commit.message, '[RELEASE]')",
            f"contains(github.event.pull_request.labels.*.name, '{VALIDATION_JOB_LABELS[job_name]}')",
        ]:
            if token not in job_block:
                errors.append(f"{workflow_rel} job {job_name} missing validation gate token: {token}")


def verify_build_orchestration_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    text = path.read_text(encoding="utf-8")
    if workflow_rel == ".github/workflows/build.yml":
        for forbidden in ["workflow_dispatch:", "\n  push:", "\n  pull_request:", "\n  schedule:"]:
            if forbidden in text:
                errors.append(f"{workflow_rel} must be reusable only; found event trigger {forbidden.strip()}")
        for token in [
            "workflow_call:",
            "mode:",
            "sync_binaries:",
            "release:",
            "if: inputs.mode == 'build'",
            "inputs.mode == 'publish'",
            "msbuild imm.sln /t:Rebuild",
            "macos-standalone-metal-sample1.json",
            "[skip ci]",
        ]:
            if token not in text:
                errors.append(f"{workflow_rel} missing build/publish orchestration token: {token}")
        return

    if workflow_rel != ".github/workflows/ci-validation.yml":
        return
    for token in [
        "name: Build and Validation Pipeline",
        "- quick",
        "- build",
        "- full",
        "- hardware",
        "- release",
        "uses: ./.github/workflows/build.yml",
        "uses: ./.github/workflows/web-pages.yml",
        "actions: write",
        "contents: write",
        "mode: build",
        "mode: publish",
        "needs.validation-evidence.result == 'success'",
        "needs.web.result == 'success'",
        "name: Deploy Web Player Pages",
        "uses: actions/deploy-pages@v5",
    ]:
        if token not in text:
            errors.append(f"{workflow_rel} missing unified pipeline token: {token}")


def verify_self_hosted_hardware_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    hardware_workflows = {
        ".github/workflows/ci-device.yml",
        ".github/workflows/ci-engine.yml",
        ".github/workflows/ci-gpu.yml",
    }
    if workflow_rel not in hardware_workflows:
        return

    text = path.read_text(encoding="utf-8")
    for token in [
        "workflow_call:",
        "hardware:",
        "description: Run explicitly requested jobs requiring private hardware.",
        "default: false",
        "type: boolean",
    ]:
        if token not in text:
            errors.append(f"{workflow_rel} missing hardware input contract token: {token}")

    for match in re.finditer(
        r"^  (?P<name>[A-Za-z0-9_-]+):\n(?P<body>.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)",
        text,
        re.MULTILINE | re.DOTALL,
    ):
        job_name = match.group("name")
        body = match.group("body")
        self_hosted = re.search(r"^    runs-on:.*\bself-hosted\b", body, re.MULTILINE) is not None
        hardware_gated = "inputs.hardware" in body
        if self_hosted and not hardware_gated:
            errors.append(f"{workflow_rel} self-hosted job {job_name} must require inputs.hardware")
        if hardware_gated and not self_hosted:
            errors.append(f"{workflow_rel} hosted job {job_name} must not require inputs.hardware")


def verify_web_pipeline_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    text = path.read_text(encoding="utf-8")
    if workflow_rel == ".github/workflows/web-pages.yml":
        for token in ["workflow_call:", "uses: actions/upload-pages-artifact@v5"]:
            if token not in text:
                errors.append(f"{workflow_rel} missing reusable web build token: {token}")
        for forbidden in ["\n  push:", "\n  pull_request:", "\n  paths:", "uses: actions/deploy-pages@"]:
            if forbidden in text:
                errors.append(f"{workflow_rel} must not trigger or deploy independently; found {forbidden.strip()}")
        return

    if workflow_rel != ".github/workflows/ci-validation.yml":
        return

    match = re.search(
        r"^  web:\n(?P<body>.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)",
        text,
        re.MULTILINE | re.DOTALL,
    )
    if not match:
        errors.append(f"{workflow_rel} missing web orchestration job")
        return

    web_body = match.group("body")
    for token in [
        "github.event_name == 'pull_request'",
        "github.event_name == 'schedule'",
        "github.event_name == 'workflow_dispatch' && inputs.mode != 'quick'",
        "github.event_name == 'push'",
        "contains(github.event.head_commit.message, '[CI BUILD]')",
        "contains(github.event.head_commit.message, '[CI VALIDATION]')",
        "contains(github.event.head_commit.message, '[RELEASE]')",
        "uses: ./.github/workflows/web-pages.yml",
    ]:
        if token not in web_body:
            errors.append(f"{workflow_rel} web job missing build-equivalent gate token: {token}")

    deploy_match = re.search(
        r"^  deploy-pages:\n(?P<body>.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)",
        text,
        re.MULTILINE | re.DOTALL,
    )
    if not deploy_match:
        errors.append(f"{workflow_rel} missing Pages deployment job")
        return

    deploy_body = deploy_match.group("body")
    for token in [
        "needs.web.result == 'success'",
        "github.ref == 'refs/heads/main'",
        "uses: actions/deploy-pages@v5",
        "name: github-pages",
    ]:
        if token not in deploy_body:
            errors.append(f"{workflow_rel} deploy-pages job missing deployment gate token: {token}")


def verify_release_assets(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel != ".github/workflows/build.yml":
        return
    text = path.read_text(encoding="utf-8")
    for asset in [
        "release-assets/matrix-audit.json",
        "release-assets/matrix-audit.md",
        "release-assets/baseline-drift.json",
        "release-assets/baseline-drift.md",
    ]:
        if asset not in text:
            errors.append(f"{workflow_rel} release job must attach/include {asset}")


def verify_render_contract_references(root: Path, errors: list[str]) -> None:
    for contract_path in (root / "tests" / "baselines" / "render").glob("*.json"):
        try:
            contract = json.loads(contract_path.read_text(encoding="utf-8"))
        except json.JSONDecodeError as exc:
            errors.append(f"{contract_path.relative_to(root).as_posix()} is not valid JSON: {exc}")
            continue
        reference_capture = contract.get("reference_capture")
        if not reference_capture:
            errors.append(
                f"{contract_path.relative_to(root).as_posix()} must name a committed reference_capture"
            )
            continue
        validation = contract.get("validation")
        if not isinstance(validation, dict) or not isinstance(validation.get("expected_spatial_luma_grid"), dict):
            errors.append(
                f"{contract_path.relative_to(root).as_posix()} must require expected_spatial_luma_grid comparison"
            )
        reference_path = root / str(reference_capture)
        if not reference_path.exists():
            errors.append(
                f"{contract_path.relative_to(root).as_posix()} references missing capture: {reference_capture}"
            )

    unity_reference = root / "tests" / "baselines" / "render" / "unity-windows-directx-sample1.json"
    try:
        unity_contract = json.loads(unity_reference.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        errors.append(f"cannot read Unity reference provenance from {unity_reference}: {exc}")
        return
    provenance = unity_contract.get("provenance")
    required_provenance = {
        "camera",
        "capture_resolution",
        "freeze_time_ticks",
        "git_revision",
        "graphics_api",
        "source_run",
        "unity_version",
    }
    if not isinstance(provenance, dict):
        errors.append("Unity reference baseline must include provenance metadata")
    else:
        missing = sorted(key for key in required_provenance if provenance.get(key) in (None, ""))
        if missing:
            errors.append(f"Unity reference baseline provenance missing: {', '.join(missing)}")


def verify_unity_vulkan_full_depth_display_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel != ".github/workflows/ci-engine.yml":
        return

    text = path.read_text(encoding="utf-8")
    match = re.search(
        r"^  unity-windows-vulkan-full-depth:\n(?P<body>.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)",
        text,
        re.MULTILINE | re.DOTALL,
    )
    if not match:
        return

    body = match.group("body")
    required_tokens = [
        '$env:IMM_UNITY_VK_USE_HOST_DEPTH = "1"',
        '$env:IMM_UNITY_VK_HOST_RENDER_PASS_HAS_DEPTH = "1"',
        '--composition-mode full_depth',
        '--require "source=display"',
        '--require "composition playback freeze documents="',
        '--require "hostRenderPassHasDepth=1"',
        '--require "assumeHostDepth=0"',
        '--require "Vulkan renderer began host render pass frame with host depth"',
    ]
    for token in required_tokens:
        if token not in body:
            errors.append(f"{workflow_rel} unity-windows-vulkan-full-depth missing display-depth contract token: {token}")

    forbidden_tokens = [
        "IMM_UNITY_SMOKE_CAPTURE_CAMERA_TEXTURE",
    ]
    for token in forbidden_tokens:
        if token in body:
            errors.append(f"{workflow_rel} unity-windows-vulkan-full-depth must not use camera-target diagnostic token: {token}")


def verify_unity_same_commit_native_plugin_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel != ".github/workflows/ci-engine.yml":
        return

    text = path.read_text(encoding="utf-8")
    job_names = [
        "unity-windows-native-plugin-build",
        "unity-windows-openxr-vr",
        "unity-macos-metal-composition",
        "unity-windows-directx-player-build",
        "unity-windows-vulkan-player-build",
    ]
    job_bodies: dict[str, str] = {}
    for job_name in job_names:
        match = re.search(
            rf"^  {re.escape(job_name)}:\n(?P<body>.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)",
            text,
            re.MULTILINE | re.DOTALL,
        )
        if match:
            job_bodies[job_name] = match.group("body")

    native_body = job_bodies.get("unity-windows-native-plugin-build", "")
    for token in [
        "name: ImmPlayerPlugin-Unity",
        "path: artifacts/prebuilt-unity-native",
        "Copy-Item -Force $source.FullName $destination",
        "GetRenderEventAndDataFunc",
        "ConfigureVulkanRenderEvent",
        "name: UnityWindowsNativePluginSourceBuild",
    ]:
        if token not in native_body:
            errors.append(f"{workflow_rel} unity-windows-native-plugin-build missing same-commit contract token: {token}")

    for job_name in ["unity-windows-directx-player-build", "unity-windows-vulkan-player-build"]:
        body = job_bodies.get(job_name, "")
        for token in [
            "needs: unity-windows-native-plugin-build",
            "name: UnityWindowsNativePluginSourceBuild",
            "path: code/ImmUnitySampleProject/Packages/com.immersive-foundation.imm-unity/Plugins/x86_64",
            "versioning: None",
        ]:
            if token not in body:
                errors.append(f"{workflow_rel} {job_name} missing same-commit native plugin token: {token}")

    xr_body = job_bodies.get("unity-windows-openxr-vr", "")
    for token in [
        "needs: unity-windows-directx-player-build",
        "name: UnityWindowsDirectXPlayer",
        "player\\openxr\\ImmUnityOpenXR.exe",
        "-force-d3d12",
        "-immUrpXrSmoke",
        "[IMM_URP_XR_SMOKE] PASS api=Direct3D12",
    ]:
        if token not in xr_body:
            errors.append(f"{workflow_rel} unity-windows-openxr-vr missing URP player contract token: {token}")

    macos_body = job_bodies.get("unity-macos-metal-composition", "")
    if "name: Internal-ImmStrokeReaderPlugin-macOS" in macos_body:
        errors.append(f"{workflow_rel} macOS Editor must consume the retained reader package, not a deleted internal artifact")
    for token in [
        "name: ImmPlayerPlugin-Unity",
        "name: ImmStrokeReaderPlugin-Unity",
        "path: artifacts/prebuilt-reader-package",
        'cp "$source" "$reader"',
        "Plugins/OSX/ImmUnityPlugin.bundle",
        'chmod +x "$plugin_binary"',
        "codesign --verify --deep --strict",
        "name: Build Unity macOS Metal smoke player and run project Play-button smoke",
        "buildMethod: ImmPlayer.Editor.BuildAutomation.BuildMacOSMetalSmokePlayerAndRunEditorPlayModeSmoke",
        "manualExit: true",
        "name: Confirm Unity project Play-button smoke capture",
        "-immSmokeCapturePath",
        '$app/Contents/MacOS',
        "-perm -111",
        "enableGpu: true",
        "cacheUnityInstallationOnMac: true",
    ]:
        if token not in macos_body:
            errors.append(
                f"{workflow_rel} unity-macos-metal-composition missing same-commit native plugin token: {token}"
            )

    editor_play_match = re.search(
        r"(?ms)^\s*- name: Build Unity macOS Metal smoke player and run project Play-button smoke\s*$.*?(?=^\s*- name:|\Z)",
        macos_body,
    )
    editor_play_body = editor_play_match.group(0) if editor_play_match else ""
    if not editor_play_body:
        errors.append(f"{workflow_rel} Unity Editor Play build-and-capture step is missing")
    elif "manualExit: true" not in editor_play_body:
        errors.append(
            f"{workflow_rel} Unity Editor Play build-and-capture step must let the editor method exit after capture"
        )


def verify_android_parallel_validation_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel not in {".github/workflows/ci-engine.yml", ".github/workflows/ci-engine-android.yml"}:
        return
    text = path.read_text(encoding="utf-8")
    bodies = dict(re.findall(
        r"^  ([A-Za-z0-9_-]+):\n(.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)", text, re.MULTILINE | re.DOTALL))
    if workflow_rel == ".github/workflows/ci-engine.yml":
        quest = bodies.get("unity-android-quest-player-build", "")
        consumer = bodies.get("unity-android-openxr-quest-vr", "")
        if "inputs.evidence_scope == 'quest'" not in quest or "CI_ENABLE_VR_CHECKS" in quest:
            errors.append("Quest APK production must run independently of VR checks")
        if "vars.CI_ENABLE_VR_CHECKS == 'true'" not in consumer:
            errors.append("Quest hardware validation must require VR checks")
        if "name: Internal-ImmViewerPlugin-Android" not in quest or "ImmPlayerPlugin-Unity" in quest:
            errors.append("Quest APK must consume the Android plugin directly, independent of desktop packaging")
        if "needs: unity-android-quest-player-build" in consumer or "name: Intermediate-UnityQuestPlayer" not in consumer:
            errors.append("Quest hardware validation must consume its independent same-commit player build")
        cache_bodies = [quest]
        if any(name in bodies for name in ["unity-android-player-build", "unity-android-device-validation", "unity-android-vulkan"]):
            errors.append("Hosted Android jobs must run in the early Android workflow, not the late engine workflow")
    else:
        build = bodies.get("unity-android-player-build", "")
        device = bodies.get("unity-android-device-validation", "")
        aggregate = bodies.get("unity-android-vulkan", "")
        cache_bodies = [build]
        for body, label in [(build, "build"), (device, "device")]:
            for token in ["fail-fast: false", "matrix:"]:
                if token not in body:
                    errors.append(f"Android {label} must run independent matrix variants without cancelling its sibling")
        for token in ["variant: nonxr", "variant: urp", "BuildAndroidVulkanNonXrSmokePlayer", "BuildAndroidVulkanUrpSmokePlayer", "path: ${{ matrix.shell_apk }}", "name: Internal-ImmViewerPlugin-Android"]:
            if token not in build:
                errors.append(f"Android independent player build missing contract: {token}")
        for token in ["needs: unity-android-player-build", "variant: [nonxr, urp]", "matrix.variant == 'nonxr'", "matrix.variant == 'urp'", "if: always() && matrix.variant == 'urp'", "name: Intermediate-UnityAndroid-build-${{ matrix.variant }}"]:
            if token not in device:
                errors.append(f"Android device matrix missing contract: {token}")
        for token in ["Require Android runtime producer acceptance", "$result.passed -ne $true", "Missing Firebase runtime result", "Firebase runtime producer rejected"]:
            if token not in device:
                errors.append(f"Android producer must fail on missing/rejected runtime evidence: {token}")
        for token in ["always() &&", "needs: [unity-android-player-build, unity-android-device-validation]", "pattern: Intermediate-UnityAndroid-*", "merge-multiple: true", 'test "$BUILD_RESULT" = success', 'test "$DEVICE_RESULT" = success', "name: UnityAndroidVulkan"]:
            if token not in aggregate:
                errors.append(f"Android evidence aggregation missing required branch gate: {token}")
        download = re.search(r"(?ms)^      - name: Download same-commit Android Unity native plugin\n.*?(?=^      - |\Z)", build)
        if not download or "uses: actions/download-artifact@v4" not in download.group() or "name: Internal-ImmViewerPlugin-Android" not in download.group():
            errors.append("Early Android players must download their same-run native Android build artifact")
        elif re.search(r"^          (run-id|repository):", download.group(), re.MULTILINE):
            errors.append("Early Android native plugin download must not select another run or repository")
        for token in ["Stage same-commit Android Unity native plugin", "repack_android_native_library.py", "--entry lib/arm64-v8a/libImmUnityPlugin.so", "--classification-json artifacts/unity-android-vulkan/android-vulkan-status.json"]:
            if token not in text:
                errors.append(f"Early Android native provenance/result contract missing: {token}")
    for body in cache_bodies:
        for platform in ["x86_64", "macOS", "OSX", "iOS", "WebGL"]:
            if f"!code/ImmUnitySampleProject/Packages/**/Plugins/{platform}/**" not in body:
                errors.append(f"Android shell cache must exclude unrelated {platform} plugins")
        if "!code/ImmUnitySampleProject/Packages/com.immersive-foundation.imm-unity/Plugins/Android/libs/arm64-v8a/libImmUnityPlugin.so" not in body:
            errors.append("Android shell cache must exclude the native plugin injected after cache restore")


def verify_early_android_orchestration_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel != ".github/workflows/ci-validation.yml":
        return
    root = path.parents[2]
    def jobs(text: str) -> dict[str, str]:
        return dict(re.findall(r"^  ([A-Za-z0-9_-]+):\n(.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)", text, re.MULTILINE | re.DOTALL))
    def normalize(expression: str) -> str:
        return re.sub(r"\s+", "", expression).removeprefix("${{").removesuffix("}}")
    def condition(body: str) -> str:
        match = re.search(r"^    if: ([^\n]*)\n((?:      [^\n]*\n)*)", body, re.MULTILINE)
        if not match:
            return ""
        return normalize(match.group(2) if match.group(1).strip() in {">-", ">", "|"} else match.group(1))
    validation = jobs(path.read_text(encoding="utf-8"))
    build_text = (root / ".github/workflows/build.yml").read_text(encoding="utf-8")
    runtime = jobs(build_text).get("android-runtime", "")
    for token in ["needs: build-android", "uses: ./.github/workflows/ci-engine-android.yml", "secrets: inherit", "actions: write", "contents: read", "evidence_scope: ${{ inputs.validation_evidence_scope }}"]:
        if token not in runtime:
            errors.append(f"Early Android runtime orchestration missing: {token}")
    needs = re.search(r"^    needs: ([^\n]+)$", runtime, re.MULTILINE)
    if not needs or needs.group(1).strip() != "build-android":
        errors.append("Early Android runtime must depend only on build-android, without waiting for packaging/other native jobs")
    if condition(runtime) != "inputs.mode=='build'&&inputs.validate_android_runtime":
        errors.append("Early Android runtime must be restricted to opted-in build mode")
    input_match = re.search(r"^      validate_android_runtime:\n(.*?)(?=^      \S|^permissions:|\Z)", build_text, re.MULTILINE | re.DOTALL)
    if not input_match or "type: boolean" not in input_match.group() or "default: false" not in input_match.group():
        errors.append("Android runtime validation must remain an explicit boolean opt-in defaulting false")
    caller = validation.get("build", "")
    opt_in = re.search(r"^      validate_android_runtime: ([^\n]*)\n((?:        [^\n]*\n)*)", caller, re.MULTILINE)
    opt_in_value = "" if not opt_in else (opt_in.group(2) if opt_in.group(1).strip() in {">-", ">", "|"} else opt_in.group(1))
    engine = validation.get("engine", "")
    if not opt_in or normalize(opt_in_value) != condition(engine):
        errors.append("Early Android opt-in must match the late Engine full/hardware/release/label/commit conditions")
    scope = re.search(r"^      validation_evidence_scope: (.+)$", caller, re.MULTILINE)
    engine_scope = re.search(r"^      evidence_scope: (.+)$", engine, re.MULTILINE)
    if not scope or not engine_scope or normalize(scope.group(1)) != normalize(engine_scope.group(1)):
        errors.append("Early Android and late Engine must receive the same evidence scope")
    if "needs: build" not in engine:
        errors.append("Late Engine evidence must wait for the nested early Android build branch")
    report = validation.get("validation-evidence", "")
    if not re.search(r"(?m)^      - build$", report):
        errors.append("Final evidence must depend on build to observe early Android failures")
    diagnostic = re.search(r"(?ms)^      - name: Download early Android runtime evidence\n.*?(?=^      - |\Z)", report)
    for token in ["always()", "needs.engine.result != 'skipped'", "needs.build.result == 'failure'", "pattern: UnityAndroidVulkan", "path: artifacts/validation-evidence/input"]:
        if not diagnostic or token not in diagnostic.group():
            errors.append(f"Final evidence must retain failed early Android diagnostics: {token}")
    visual = re.search(r"(?ms)^      - name: Write validation visual evidence report\n.*?(?=^      - |\Z)", report)
    if not visual or "if: always()" not in visual.group():
        errors.append("Final visual evidence report must run even when artifact downloads fail")
    engine_report = jobs((root / ".github/workflows/ci-engine.yml").read_text(encoding="utf-8")).get("engine-evidence-report", "")
    for token in ['pattern: "Unity*"', '--gate-prefix "CI Engine Matrix /"']:
        if token not in engine_report:
            errors.append(f"Engine report must continue collecting required Android evidence: {token}")


def verify_unity_editor_version_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel not in {".github/workflows/ci-engine.yml", ".github/workflows/ci-engine-android.yml"}:
        return

    text = path.read_text(encoding="utf-8")
    unity_match = re.search(r'^  UNITY_VERSION:\s*["\']?([^"\'\s]+)', text, re.MULTILINE)
    android_match = re.search(r'^  UNITY_ANDROID_VULKAN_VERSION:\s*["\']?([^"\'\s]+)', text, re.MULTILINE)
    project_path = path.parents[2] / "code/ImmUnitySampleProject/ProjectSettings/ProjectVersion.txt"
    project_text = project_path.read_text(encoding="utf-8") if project_path.exists() else ""
    project_match = re.search(r"^m_EditorVersion:\s*(\S+)", project_text, re.MULTILINE)
    versions = {
        "UNITY_VERSION": unity_match.group(1) if unity_match else "",
        "UNITY_ANDROID_VULKAN_VERSION": android_match.group(1) if android_match else "",
        "project": project_match.group(1) if project_match else "",
    }
    if not all(versions.values()) or len(set(versions.values())) != 1:
        errors.append(f"{workflow_rel} Unity editor versions do not match the serialized project: {versions}")


def verify_godot_macos_clean_source_build_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel not in {".github/workflows/build.yml", ".github/workflows/ci-gpu.yml"}:
        return

    text = path.read_text(encoding="utf-8")
    job_name = "build-macos" if workflow_rel == ".github/workflows/build.yml" else "macos-godot-metal"
    match = re.search(
        rf"^  {re.escape(job_name)}:\n(?P<body>.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)",
        text,
        re.MULTILINE | re.DOTALL,
    )
    if not match:
        return

    body = match.group("body")
    tokens = [
        "rm -f code/ImmGodotSampleProject/addons/imm_viewer/bin/macos/release/libimm_godot_extension.dylib",
        "rm -f code/ImmGodotSampleProject/addons/imm_viewer/bin/macos/release/libImmGodotPlugin.dylib",
        "rm -f code/ImmGodotSampleProject/addons/imm_viewer/bin/macos/debug/libimm_godot_extension.dylib",
        "rm -f code/ImmGodotSampleProject/addons/imm_viewer/bin/macos/debug/libImmGodotPlugin.dylib",
    ]
    if workflow_rel == ".github/workflows/build.yml":
        tokens.extend([
            "rm -f code/appImmGodotGDExtension/src/*.os",
            'arch="$(uname -m)"',
            'platform=macos target=template_release arch="$arch"',
        ])
    else:
        tokens.extend([
            "name: ImmPlayerPlugin-Godot",
            "Stage macOS Godot extension build artifact",
            "cp \"$extension\" code/ImmGodotSampleProject/addons/imm_viewer/bin/macos/debug/libimm_godot_extension.dylib",
            "cp \"$native\" code/ImmGodotSampleProject/addons/imm_viewer/bin/macos/debug/libImmGodotPlugin.dylib",
            "IMM_GODOT_DEBUG=1",
            'IMM_GODOT_LOG_FILE="$PWD/artifacts/godot-smoke-macos-metal/imm-godot-native.log"',
        ])
    for token in tokens:
        if token not in body:
            errors.append(f"{workflow_rel} {job_name} missing clean artifact contract token: {token}")


def verify_full_depth_validation_report_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel != ".github/workflows/ci-validation.yml":
        return

    text = path.read_text(encoding="utf-8")
    required_tokens = [
        "Verify full depth validation evidence",
        "github.event_name == 'workflow_dispatch' && inputs.mode == 'hardware'",
        "needs.engine.result != 'skipped' && needs.gpu.result != 'skipped'",
        "python tests/tools/verify_full_depth_evidence_report.py",
        "--report artifacts/validation-evidence/view/VALIDATION_REPORT.md",
    ]
    for token in required_tokens:
        if token not in text:
            errors.append(f"{workflow_rel} missing full-depth validation report contract token: {token}")


def verify_ci_core_self_test_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    if workflow_rel != ".github/workflows/ci-core.yml":
        return

    text = path.read_text(encoding="utf-8")
    required_tokens = [
        "python tests/tools/test_write_visual_evidence_report.py",
        "python tests/tools/test_verify_full_depth_evidence_report.py",
        "python tests/tools/test_classify_composition_modes.py",
        "python tests/tools/test_classify_unity_synthetic_stereo.py",
        "python tests/tools/test_classify_android_unity_vulkan.py",
        "python tests/tools/test_classify_android_godot_vulkan.py",
        "python tests/tools/test_classify_android_standalone.py",
        "python tests/tools/test_verify_unity_test_results.py",
    ]
    for token in required_tokens:
        if token not in text:
            errors.append(f"{workflow_rel} missing CI tool self-test command: {token}")


def verify_strict_visual_validation_contract(path: Path, workflow_rel: str, errors: list[str]) -> None:
    required_by_workflow = {
        ".github/workflows/build.yml": [
            "--reference tests/baselines/render/windows-directx-sample1.ppm",
            "--contract tests/baselines/render/macos-standalone-metal-sample1.json",
        ],
        ".github/workflows/ci-device.yml": [
            "classify_android_standalone.py",
            "--classification-json artifacts/android-standalone-gles/android-gles-status.json",
            "--classification-json artifacts/android-standalone-vulkan/android-vulkan-status.json",
            "godot-android-vulkan-sample1.json",
            "vulkan_render_candidate.png",
            "/sdcard/Android/data/org.linuxfoundation.imm.godot.sample/files/imm-ftl",
            "MATRIX_EVIDENCE_SCOPE: ${{ inputs.evidence_scope }}",
            "--scope \"$MATRIX_EVIDENCE_SCOPE\"",
        ],
        ".github/workflows/ci-engine.yml": [
            "unity-macos-metal-render.png",
            "unity-macos-metal-sample1.json",
            "unity-windows-vulkan-render.png",
            "unity-render-player.log",
            "verify_synthetic_stereo_log.py",
            "--classification-json artifacts/unity-macos-metal-composition/unity-macos-metal-status.json",
            "classify_unity_macos_metal.py",
            "--classification-json artifacts\\unity-windows-vulkan-synthetic-stereo\\composition-status.json",
            "classify_unity_synthetic_stereo.py",
            "--classification-json artifacts\\unity-windows-directx-composition\\composition-status.json",
            "--classification-json artifacts\\unity-windows-vulkan-ordered-overlay\\composition-status.json",
            "--classification-json artifacts\\unity-windows-vulkan-full-depth\\composition-status.json",
            "--reference tests/baselines/render/unity-windows-directx-sample1.png",
            "render candidate capture=",
            "MATRIX_EVIDENCE_SCOPE: ${{ inputs.evidence_scope }}",
            "--scope \"$MATRIX_EVIDENCE_SCOPE\"",
        ],
        ".github/workflows/ci-gpu.yml": [
            "godot-vulkan-render.ppm",
            "Run Godot Vulkan render-only baseline smoke",
            "godot-windows-vulkan-sample1.json",
            "classify_windows_godot_vulkan.py",
            "--classification-json artifacts\\godot-smoke-windows-vulkan\\windows-godot-vulkan-status.json",
            "--classification-json artifacts/godot-smoke-macos-metal/composition-status.json",
            "metal_render_baseline.png",
            "--reference tests/baselines/render/windows-directx-sample1.ppm",
            "MATRIX_EVIDENCE_SCOPE: ${{ inputs.evidence_scope }}",
            "--scope \"$MATRIX_EVIDENCE_SCOPE\"",
            "godot-vulkan-full-depth-diagnostic.png",
            "godot-vulkan-ordered-overlay-diagnostic.png",
        ],
        ".github/workflows/ci-engine-android.yml": [
            "unity-android-vulkan-render.png",
            "unity-android-vulkan-sample1.json",
            "[IMM_UNITY_ANDROID_VK_CI_FRAME_PACING_20260803] optimizedFramePacing=0",
            "unity-android-vulkan-synthetic-stereo.png",
            "unity-android-vulkan-synthetic-left.png",
            "unity-android-vulkan-synthetic-right.png",
            "MATRIX_EVIDENCE_SCOPE: ${{ inputs.evidence_scope }}",
        ],
        ".github/workflows/web-pages.yml": [
            "sample1-web-render-metrics.json",
            "WebPlayerValidationEvidence",
            "--product web",
            "--renderer webgl",
            'LIBGL_ALWAYS_SOFTWARE: "1"',
        ],
        ".github/workflows/ci-validation.yml": [
            "WebPlayerValidationEvidence",
            "iOSStandaloneMetal",
            "artifacts/validation-evidence/input/iOSStandaloneMetal",
            "needs.web.result",
            "--required-evidence-scope",
        ],
    }
    required_tokens = required_by_workflow.get(workflow_rel)
    if not required_tokens:
        return
    text = path.read_text(encoding="utf-8")
    for token in required_tokens:
        if token not in text:
            errors.append(f"{workflow_rel} missing strict visual validation token: {token}")


def verify_godot_vulkan_smoke_contract(root: Path, errors: list[str]) -> None:
    script_rel = "code/projects/windows/run-godot-vulkan-visual-baseline-smoke.ps1"
    script_path = root / script_rel
    if not script_path.exists():
        errors.append(f"Missing Godot Vulkan smoke script: {script_rel}")
        return

    text = script_path.read_text(encoding="utf-8")
    required_tokens = [
        "visual smoke scene composition diagnostics",
        "visual smoke PPM scene composition diagnostics",
        "ordered overlay IMM diagnostics",
        "scene composition full depth probe missing failed",
        "scene composition ordered overlay probe missing failed",
    ]
    for token in required_tokens:
        if token not in text:
            errors.append(f"{script_rel} missing composition smoke contract token: {token}")


def verify_android_native_artifact_lifetime(root: Path, errors: list[str]) -> None:
    """Early Android consumers may wait behind serialized Unity jobs."""
    text = (root / ".github/workflows/build.yml").read_text(encoding="utf-8")
    artifact = "Internal-ImmViewerPlugin-Android"
    uploads = re.finditer(r"(?ms)^    - name: .*?\n.*?(?=^    - |^  [\w-]+:|\Z)", text)
    producer = next((step.group() for step in uploads
                     if "uses: actions/upload-artifact@" in step.group()
                     and f"name: {artifact}\n" in step.group()), "")
    retention = re.search(r"retention-days:\s*(\d+)", producer)
    if not retention or int(retention.group(1)) < 7:
        errors.append("Same-run Android Unity native input must retain at least seven days for queued consumers")
    cleanup = re.search(r"(?ms)^    - name: Delete intermediate plugin artifacts\n.*?(?=^    - |^  [\w-]+:|\Z)", text)
    if cleanup and artifact in cleanup.group():
        errors.append("Native packaging must not delete the Android Unity input before queued player builds consume it")


def verify_unity_license_ownership(root: Path, errors: list[str]) -> None:
    """Serialize actual shared-license owners without locking reusable parents."""
    group = "imm-shared-unity-license"
    owner_count = 0
    for path in (root / ".github/workflows").glob("*.yml"):
        text = path.read_text(encoding="utf-8")
        blocks = re.finditer(r"(?ms)^  ([\w-]+):\n(.*?)(?=^  [\w-]+:|\Z)", text)
        for match in blocks:
            job_name, block = match.groups()
            owner = bool(re.search(
                r"uses:\s*game-ci/unity-(?:builder|test-runner)@"
                r"|python3?\s+tests/tools/run_unity_editor_native_tests\.py", block
            ))
            label = f"{path.name} job {job_name}"
            if not owner:
                if group in block:
                    errors.append(f"{label} must not lock shared Unity license without owning it")
                continue
            owner_count += 1
            concurrency = re.search(r"(?m)^    concurrency:\n((?:^      [^\n]*\n)+)", block)
            settings = concurrency.group(1) if concurrency else ""
            required = [f"'{group}'" if path.name == "ci-unity-startup-diagnostic.yml" else f"group: {group}",
                        "queue: max", "cancel-in-progress: false"]
            for token in required:
                if token not in settings:
                    errors.append(f"{label} missing shared-license ownership setting: {token}")
            if path.name == "ci-unity-startup-diagnostic.yml":
                if "inputs.profile == 'inspect'" not in settings or "github.run_id" not in settings:
                    errors.append(f"{label} must avoid taking shared license for inspect-only diagnostics")
            elif "${{" in settings:
                errors.append(f"{label} must use repository-global Unity license group")
            if re.search(r"^    uses:", block, re.M):
                errors.append(f"{label} must not lock a reusable workflow caller")
    if owner_count != 10:
        errors.append(f"Expected 10 shared Unity license-owner job definitions, found {owner_count}; audit ownership changes")


def verify_release_apple_policy(root: Path, errors: list[str]) -> None:
    workflows = root / ".github/workflows"

    def jobs(name: str) -> dict[str, str]:
        text = (workflows / name).read_text(encoding="utf-8")
        return dict(re.findall(r"(?ms)^  ([\w-]+):\n(.*?)(?=^  [\w-]+:|\Z)", text))

    for workflow, flavor in (("ci-engine.yml", "Device"), ("ci-ios.yml", "Simulator")):
        lane = jobs(workflow)
        export = lane.get("unity-ios-export", "")
        compile_job = lane.get("unity-ios-player-build", "")
        artifact = f"name: UnityIOS{flavor}Xcode\n"
        if "needs: unity-ios-export" not in compile_job or artifact not in export or artifact not in compile_job:
            errors.append(f"{workflow} must pass the Unity {flavor} export to Xcode")
        if flavor == "Simulator" and "needs: unity-ios-simulator-native" not in export:
            errors.append("Simulator export requires same-commit native libraries")

    pipeline = jobs("ci-validation.yml")
    build_jobs = jobs("build.yml")
    apk = build_jobs.get("quest-apk", "")
    if not re.search(r"^    needs: build-android$", apk, re.MULTILINE):
        errors.append("Quest APK must depend only on the native Android job")
    for token in ("if: inputs.mode == 'editor' || (inputs.mode == 'build' && inputs.build_quest_apk)",
                  "uses: ./.github/workflows/ci-engine.yml", "evidence_scope: quest",
                  "editor_only: ${{ inputs.mode == 'editor' }}"):
        if token not in apk:
            errors.append(f"Quest APK build workflow missing {token}")
    if "quest-apk" in pipeline or "needs: build" not in pipeline.get("engine", ""):
        errors.append("Engine hardware checks must consume the Quest APK produced inside Build")
    trigger = pipeline["build"].partition("build_quest_apk:")[2].partition("release:")[0]
    for token in ("github.event_name == 'push'", "github.event_name == 'workflow_dispatch'",
                  "inputs.mode == 'build'", "inputs.mode == 'full'", "inputs.mode == 'hardware'",
                  "inputs.mode == 'release'",
                  "contains(github.event.head_commit.message, '[CI VALIDATION]')",
                  "contains(github.event.head_commit.message, '[RELEASE]')"):
        if token not in trigger:
            errors.append(f"Quest APK trigger missing {token}")
    if "github.ref" in trigger:
        errors.append("Quest APK pushes must be gated by commit tags")
    if "[CI BUILD]" in trigger or "[CI BUILD EDITOR]" in trigger:
        errors.append("Build-only tags must not opt into the combined Quest APK job")
    for job in ("build", "macos", "web"):
        if "contains(github.event.head_commit.message, '[CI BUILD]')" not in pipeline[job] or \
                "!contains(github.event.head_commit.message, '[CI BUILD EDITOR]')" not in pipeline[job]:
            errors.append(f"General and editor-only triggers must be separated for {job}")
    for token in ("mode: editor", "contains(github.event.head_commit.message, '[CI BUILD EDITOR]')",
                  "inputs.mode == 'editor'", "uses: ./.github/workflows/build.yml"):
        if token not in pipeline.get("editor", ""):
            errors.append(f"Quest editor trigger missing {token}")
    for token in ("needs: quest-apk", "github.ref == 'refs/heads/main'", "name: ImmUnityEditor-Quest",
                  "publish_editor.py", "group: imm-editor-latest"):
        if token not in build_jobs.get("publish-editor", ""):
            errors.append(f"Quest preview publication missing {token}")
    for token in ("if: inputs.mode == 'editor'", "evidence_scope: windows-editor", "editor_only: true"):
        if token not in build_jobs.get("windows-editor", ""):
            errors.append(f"Windows editor workflow missing {token}")
    editor_jobs = jobs("ci-engine.yml")
    for token in ("inputs.evidence_scope == 'windows-editor' && inputs.editor_only",
                  "build-unity-plugins.ps1", "Internal-ImmEditor-Native-Windows"):
        if token not in editor_jobs.get("unity-windows-editor-native", ""):
            errors.append(f"Windows editor native build missing {token}")
    for token in ("needs: unity-windows-editor-native", "Internal-ImmEditor-Native-Windows",
                  "mkdir -p artifacts/windows-editor/player", "chownFilesTo: ${{ steps.windows_output.outputs.owner }}",
                  "targetPlatform: StandaloneWindows64",
                  "ImmUrpXrBuild.BuildWindowsEditorPlayer",
                  "package_windows_editor.py", "ImmUnityEditor-Windows.zip"):
        if token not in editor_jobs.get("unity-windows-editor", ""):
            errors.append(f"Windows editor player build missing {token}")
    for token in ("needs: windows-editor", "github.ref == 'refs/heads/main'", "name: ImmUnityEditor-Windows",
                  "publish_editor.py editor-preview/ImmUnityEditor-Windows.zip", "group: imm-editor-latest"):
        if token not in build_jobs.get("publish-windows-editor", ""):
            errors.append(f"Windows preview publication missing {token}")
    packaging = build_jobs["package-unity-plugins"]
    for token in ("inputs.release && 'macos-15-intel'", 'architectures="arm64;x86_64"',
                  "arch=universal", 'lipo "$binary" -verify_arch arm64 x86_64'):
        if token not in build_jobs["build-macos"]:
            errors.append(f"Missing universal macOS release build requirement: {token}")
    if "      - build-macos\n" in packaging:
        errors.append("Unity packaging must not wait for the standalone viewer or Godot")
    if "needs: [build, core]" not in pipeline.get("sync-unity", ""):
        errors.append("Unity integration sync must depend on its own builds and core checks")
    if "needs: [build, macos]" not in pipeline.get("godot", ""):
        errors.append("Godot packages require all three platform builds")
    if "needs.godot.result == 'success'" not in pipeline.get("publish", ""):
        errors.append("Full publication must still require the Godot package")
    for required in ("build-ios", "build-windows", "build-android"):
        if f"      - {required}\n" not in packaging:
            errors.append(f"Unity packages require {required}")
    for lane, checks in {
        "device": ("ios-device-smoke",),
        "engine": ("unity-macos-metal-composition", "unity-ios-export", "unity-ios-player-build"),
        "gpu": ("macos-standalone-metal", "macos-godot-metal"),
        "ios": (),
    }.items():
        advisory = pipeline.get(f"apple-{lane}", "")
        if ("needs: [build, publish]" not in advisory or f"uses: ./.github/workflows/ci-{lane}.yml" not in advisory
                or (checks and "evidence_scope: apple" not in advisory)):
            errors.append(f"Apple {lane} validation must run separately after the publication decision")
        lane_jobs = jobs(f"ci-{lane}.yml")
        for check in checks:
            if "inputs.evidence_scope != 'release'" not in lane_jobs[check]:
                errors.append(f"{check} must stay outside required release jobs")
    if "inputs.evidence_scope != 'release'" not in jobs("ci-device.yml")["device-evidence-report"]:
        errors.append("Release evidence must not require iOS device artifacts")

    build = (root / ".github/workflows/build.yml").read_text(encoding="utf-8")
    smoke = re.search(r"(?ms)^    - name: Smoke macOS Godot Metal visual playback\n(.*?)(?=^    - name:|\Z)", build).group(1)
    if "if: inputs.release || env.IMM_CI_ENABLE_GPU_SMOKE == '1'" not in smoke:
        errors.append("Release macOS builds must run the advisory Godot Metal playback/audio smoke")
    for token in ("IMM Godot Metal visual smoke passed", "requested=AVFoundation active=AVFoundation", "test -s artifacts/godot-smoke-macos-metal/metal_visual_smoke.png"):
        if token not in smoke:
            errors.append(f"Release macOS Godot smoke is missing required proof: {token}")
    gpu = (root / ".github/workflows/ci-gpu.yml").read_text(encoding="utf-8")
    extended = re.search(r"(?ms)^  macos-godot-metal:\n(.*?)(?=^  [\w-]+:|\Z)", gpu).group(1)
    if "inputs.evidence_scope != 'release'" not in extended:
        errors.append("Extended macOS Godot GPU checks must run outside required release jobs")
    retained = re.search(r"(?ms)^  macos-standalone-metal:\n(.*?)(?=^  [\w-]+:|\Z)", gpu).group(1)
    if "cp artifacts/prebuilt-macos-viewer/validation/preflight.json" not in retained:
        errors.append("Artifact verification must retain preflight evidence from the actual Mac renderer")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", type=Path, default=Path.cwd())
    args = parser.parse_args()

    root = args.repo_root.resolve()
    errors: list[str] = []

    verify_release_apple_policy(root, errors)
    verify_godot_vulkan_smoke_contract(root, errors)
    for workflow_rel, jobs in REQUIRED_JOBS.items():
        workflow_path = root / workflow_rel
        if not workflow_path.exists():
            errors.append(f"Missing workflow: {workflow_rel}")
            continue
        if workflow_rel in {".github/workflows/build.yml", ".github/workflows/web-pages.yml"} or (
            workflow_rel.startswith(".github/workflows/ci-") and workflow_rel != ".github/workflows/ci-validation.yml"
        ):
            verify_reusable_workflow(workflow_path, workflow_rel, errors)
        verify_build_orchestration_contract(workflow_path, workflow_rel, errors)
        verify_self_hosted_hardware_contract(workflow_path, workflow_rel, errors)
        verify_web_pipeline_contract(workflow_path, workflow_rel, errors)
        verify_manifest_status_arguments(workflow_path, workflow_rel, errors)
        verify_release_assets(workflow_path, workflow_rel, errors)
        verify_unity_vulkan_full_depth_display_contract(workflow_path, workflow_rel, errors)
        verify_unity_same_commit_native_plugin_contract(workflow_path, workflow_rel, errors)
        verify_android_parallel_validation_contract(workflow_path, workflow_rel, errors)
        verify_early_android_orchestration_contract(workflow_path, workflow_rel, errors)
        verify_unity_editor_version_contract(workflow_path, workflow_rel, errors)
        verify_godot_macos_clean_source_build_contract(workflow_path, workflow_rel, errors)
        verify_full_depth_validation_report_contract(workflow_path, workflow_rel, errors)
        verify_ci_core_self_test_contract(workflow_path, workflow_rel, errors)
        verify_strict_visual_validation_contract(workflow_path, workflow_rel, errors)
        workflow = load_workflow(workflow_path)
        actual_jobs = workflow.get("jobs", {})
        for job_name, required_steps in jobs.items():
            job = actual_jobs.get(job_name)
            if not job:
                errors.append(f"{workflow_rel} missing job {job_name}")
                continue
            names = step_names(job)
            for required_step in required_steps:
                if required_step not in names:
                    errors.append(f"{workflow_rel} job {job_name} missing step {required_step!r}")

            if job_name in REQUIRED_JOB_TIMEOUTS.get(workflow_rel, set()) and not has_positive_timeout(job.get("timeout-minutes")):
                errors.append(f"{workflow_rel} job {job_name} must set a positive timeout-minutes")

            required_timeout_steps = REQUIRED_STEP_TIMEOUTS.get(workflow_rel, {}).get(job_name, set())
            actual_steps = steps_by_name(job)
            for step_name in required_timeout_steps:
                step = actual_steps.get(step_name)
                if step is not None and not has_positive_timeout(step.get("timeout-minutes")):
                    errors.append(f"{workflow_rel} job {job_name} step {step_name!r} must set a positive timeout-minutes")

            required_always_steps = REQUIRED_ALWAYS_STEPS.get(workflow_rel, {}).get(job_name, set())
            for step_name in required_always_steps:
                step = actual_steps.get(step_name)
                if step is not None and step.get("if") != "always()":
                    errors.append(f"{workflow_rel} job {job_name} step {step_name!r} must run with if: always()")

            required_labels = REQUIRED_RUNS_ON.get(workflow_rel, {}).get(job_name)
            if required_labels:
                actual_labels = runs_on_labels(job.get("runs-on"))
                missing_labels = required_labels - actual_labels
                if missing_labels:
                    errors.append(f"{workflow_rel} job {job_name} missing runs-on labels: {sorted(missing_labels)}")

    # Cleanup must wait for the entire pipeline, not a successful report inside
    # a failed run. Otherwise an isolated job retry loses its retained inputs.
    validation_text = (root / ".github/workflows/ci-validation.yml").read_text()
    cleanup_match = re.search(r"(?ms)^  cleanup-evidence:\n.*?(?=^  [\w-]+:|\Z)", validation_text)
    cleanup = cleanup_match.group() if cleanup_match else ""
    required_cleanup_contract = [
        "needs.validation-evidence.result == 'success'",
        "!contains(needs.*.result, 'failure')",
        "!contains(needs.*.result, 'cancelled')",
        "vars.CI_VALIDATION_DEBUG_ARTIFACTS != 'true'",
        "needs: [build, macos, godot, sync-unity, web, core, device, engine, gpu, ios, validation-evidence]",
        "python tests/tools/delete_ci_artifacts.py",
        "--require-successful-jobs",
    ]
    for contract in required_cleanup_contract:
        if contract not in cleanup:
            errors.append(f"Final evidence cleanup missing pipeline-success contract: {contract}")
    if "delete_ci_artifacts.py" in validation_text.replace(cleanup, ""):
        errors.append("Validation artifacts must only be deleted by final evidence cleanup")
    for workflow_name in ["ci-core.yml", "ci-device.yml", "ci-engine.yml", "ci-engine-android.yml", "ci-gpu.yml"]:
        if "delete_ci_artifacts.py" in (root / ".github/workflows" / workflow_name).read_text():
            errors.append(f"{workflow_name} must retain report inputs for isolated job retries")

    for workflow_rel, workflow_files in REQUIRED_WORKFLOW_TRIGGERS.items():
        workflow_path = root / workflow_rel
        if not workflow_path.exists():
            errors.append(f"Missing workflow: {workflow_rel}")
            continue
        verify_consolidated_workflow(workflow_path, workflow_rel, workflow_files, errors)

    verify_early_android_orchestration_contract(root / ".github/workflows/ci-validation.yml", ".github/workflows/ci-validation.yml", errors)
    verify_render_contract_references(root, errors)
    verify_unity_license_ownership(root, errors)
    verify_android_native_artifact_lifetime(root, errors)

    if errors:
        for error in errors:
            print(error, file=sys.stderr)
        return 1

    checked = sum(len(jobs) for jobs in REQUIRED_JOBS.values())
    print(f"Workflow matrix verified: {checked} jobs")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
