#!/usr/bin/env python3
"""Build a self-contained Windows app with the CLI from a local SSMCP checkout."""

import argparse
from contextlib import contextmanager
import hashlib
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parent.parent


@contextmanager
def cargo_output_lock(target_dir):
    # Hold the same lock as other Project Z builds until publish has copied the CLI.
    shared = Path("/var/tmp/project-z-cargo-target")
    if not sys.platform.startswith("linux") or target_dir.resolve() != shared:
        yield
        return
    import fcntl

    with (shared / ".project-z-cargo-owner.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        yield


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ssmcp-source", type=Path, default=ROOT.parent / "ssmcp")
    parser.add_argument("--arch", choices=["x64", "arm64"], default="x64")
    args = parser.parse_args()
    source = args.ssmcp_source.resolve()
    required = ("Cargo.toml", "src/client/desktop.rs", "src/client/launch.rs")
    if not all((source / name).is_file() for name in required):
        parser.error("use the SSMCP checkout with desktop events and temporary launch options")

    if sys.platform.startswith("linux") and args.arch == "x64":
        rust_target = "x86_64-pc-windows-gnu"
    elif sys.platform == "win32":
        rust_arch = "aarch64" if args.arch == "arm64" else "x86_64"
        rust_target = f"{rust_arch}-pc-windows-msvc"
    else:
        parser.error("build on Windows, or cross-build x64 on Linux with MinGW-w64")

    output = ROOT / "artifacts" / f"win-{args.arch}"
    metadata = json.loads(subprocess.check_output(
        ["cargo", "metadata", "--locked", "--no-deps", "--format-version=1"], cwd=source,
    ))
    target_dir = Path(metadata["target_directory"])
    with cargo_output_lock(target_dir):
        subprocess.run(
            ["cargo", "build", "--locked", "--release", "--bin", "ssmcp", "--target", rust_target],
            cwd=source, check=True,
        )
        cli = target_dir / rust_target / "release" / "ssmcp.exe"
        subprocess.run(
            ["dotnet", "publish", str(ROOT / "src/Ssmcp.Windows.csproj"),
             "-c", "Release", "-r", f"win-{args.arch}", "--self-contained", "true",
             f"-p:SsmcpCli={cli}", "-o", str(output), "-warnaserror"],
            cwd=ROOT, check=True,
        )
        embedded = output / "cli" / "ssmcp.exe"
        if cli.read_bytes() != embedded.read_bytes():
            raise RuntimeError("published CLI differs from the just-built CLI")

    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=source, text=True).strip()
    changes = subprocess.check_output(["git", "status", "--porcelain"], cwd=source, text=True)
    (output / "cli-source.json").write_text(json.dumps({
        "repository": "https://github.com/LIghtJUNction/ssmcp.git",
        "commit": commit,
        "dirty": bool(changes),
        "rust_target": rust_target,
        "sha256": hashlib.sha256(embedded.read_bytes()).hexdigest(),
    }, indent=2) + "\n", encoding="utf-8")
    print(output / "SSMCP.exe")


if __name__ == "__main__":
    main()
