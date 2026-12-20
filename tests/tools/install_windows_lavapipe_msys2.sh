#!/usr/bin/env bash
set -euo pipefail

# Mesa 26.2.3 exits with STATUS_HEAP_CORRUPTION in the hosted Windows
# standalone and Godot Vulkan lanes. Keep the last validated lavapipe build
# pinned until the upstream package is known to work with these runners.
readonly mesa_version="26.1.8-1"
readonly mesa_package="mingw-w64-ucrt-x86_64-mesa-${mesa_version}-any.pkg.tar.zst"
readonly mesa_url="https://mirror.msys2.org/mingw/ucrt64/${mesa_package}"
readonly mesa_sha256="28085508e1a3f007fa5956b86adc480e7dfc79d6882c7e5270c3d5fac8acc7fa"
readonly download_path="$(mktemp --suffix=.pkg.tar.zst)"
readonly llvm_package="mingw-w64-ucrt-x86_64-llvm-libs-22.1.8-3-any.pkg.tar.zst"
readonly llvm_url="https://mirror.msys2.org/mingw/ucrt64/${llvm_package}"
readonly llvm_sha256="b22437a27246bf17447061d5c7faea5f0e457aa9a65b89dad692fe767afb1d6a"
readonly llvm_download_path="$(mktemp --suffix=.pkg.tar.zst)"

trap 'rm -f "${download_path}" "${llvm_download_path}"' EXIT
curl --fail --location --retry 3 --output "${download_path}" "${mesa_url}"
printf '%s  %s\n' "${mesa_sha256}" "${download_path}" | sha256sum --check --strict
pacman --upgrade --noconfirm "${download_path}"
pacman --query mingw-w64-ucrt-x86_64-mesa

# This Mesa binary imports libLLVM-22.dll. Current llvm-libs packages provide
# LLVM 23, and Mesa's unversioned package dependency does not retain LLVM 22.
# Keep the old ABI alongside the current toolchain, without downgrading packages.
curl --fail --location --retry 3 --output "${llvm_download_path}" "${llvm_url}"
printf '%s  %s\n' "${llvm_sha256}" "${llvm_download_path}" | sha256sum --check --strict
tar -xf "${llvm_download_path}" -C / ucrt64/bin/libLLVM-22.dll
test -f /ucrt64/bin/libLLVM-22.dll
printf 'Pinned Mesa LLVM runtime: /ucrt64/bin/libLLVM-22.dll\n'
