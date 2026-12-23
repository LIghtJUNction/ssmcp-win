"""Smoke test the actual bundled CLI and an isolated first-use config. No relay access."""
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path


def check(binary):
    exe = str(Path(binary).resolve(strict=True))
    with tempfile.TemporaryDirectory(prefix="ssmcp fresh profile ") as temp:
        home = Path(temp).resolve()
        env = os.environ.copy()
        env.update(USERPROFILE=str(home), HOME=str(home))
        env.pop("XDG_CONFIG_HOME", None)
        target = home / ".config" / "ssmcp" / "config.toml"

        def run(*args, payload=None, success=True):
            p = subprocess.run([exe, *args], cwd=home, env=env, timeout=15,
                               text=True, encoding="utf-8", capture_output=True,
                               input="" if payload is None else json.dumps(payload))
            if (p.returncode == 0) != success:
                raise RuntimeError(f"{args}: exit {p.returncode}: {p.stderr}")
            return p.stdout.strip()

        def require(ok, label):
            if not ok:
                raise RuntimeError(label)

        raw = run("config", "path")
        require(Path(raw).resolve() == target, f"escaped fixture: {raw}")
        require(not target.parent.exists(), "fixture should start with no parent")
        for prefix in [[], ["-F", str(target)]]:
            require(run(*prefix, "config", "read") == "null", "absent config must be null")
        require(json.loads(run("config", "validate"))["valid"] is True, "implicit validate failed")
        run("-F", str(target), "config", "validate", success=False)
        require(not target.parent.exists(), "validation created config directories")
        body = "[mounts]\n"
        run("config", "save", payload={"original": None, "contents": body})
        require(json.loads(run("config", "read")) == body, "first save lost contents")
        require(json.loads(run("-F", str(target), "config", "validate"))["valid"] is True,
                "explicit config no longer validates after save")
        run("config", "save", payload={"original": None, "contents": ""}, success=False)
        require(json.loads(run("config", "read")) == body, "stale save overwrote contents")
        dynamic = 'publisher_name = "${HOSTNAME}"\n' + body
        run("config", "save", payload={"original": body, "contents": dynamic})
        require(json.loads(run("config", "read")) == dynamic,
                "runtime hostname marker must remain literal in persisted configuration")
        require(json.loads(run("config", "validate"))["valid"] is True,
                "bundled CLI must support the runtime hostname marker")
        explicit = 'publisher_name = "my-desktop"\n' + body
        run("config", "save", payload={"original": dynamic, "contents": explicit})
        require(json.loads(run("config", "read")) == explicit,
                "explicit device name must remain unchanged")
        require(json.loads(run("config", "validate"))["valid"] is True,
                "explicit custom device name must remain supported")
        print("PASS: fresh default, explicit missing validation, first save, stale-write protection, runtime hostname marker and explicit override")


if __name__ == "__main__":
    check(sys.argv[1])
