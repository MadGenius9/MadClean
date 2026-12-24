"""Decide whether the Windows checks job is green, without hiding anything new.

A failed check always fails the job. An inconclusive check fails it too, unless the check is one
this hosted runner is already known to be unable to settle (tools/windows_known_inconclusive.json).
Reports are never rewritten: an inconclusive check stays inconclusive in the published evidence.
"""
import argparse
import json
import os
from pathlib import Path
import sys

MAX_JSON = 4 * 1024 * 1024
STATES = {"passed", "inconclusive", "failed"}


class GateError(ValueError):
    pass


def read_json(path):
    try:
        with path.open("rb") as handle:
            raw = handle.read(MAX_JSON + 1)
        if len(raw) > MAX_JSON:
            raise GateError(f"{path.name} is too large.")
        value = json.loads(raw.decode("utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as error:
        raise GateError(f"{path.name} is missing or unreadable.") from error
    if not isinstance(value, dict):
        raise GateError(f"{path.name} is not a JSON object.")
    return value


def known_names(document, event):
    names = set()
    for key in ("always", "pullRequestOnly"):
        entries = document.get(key)
        if not isinstance(entries, dict) or not all(isinstance(reason, str) and reason.strip() for reason in entries.values()):
            raise GateError("Each known inconclusive check needs a written reason.")
        if key == "always" or event == "pull_request":
            names.update(entries)
    return names


def evaluate(report, command, known, *, source, run, attempt):
    """Return (problems, accepted, resolved) for this exact run."""
    for name, document in (("Report", report), ("Command record", command)):
        if (document.get("sourceCommit"), document.get("runId"), document.get("runAttempt")) != (source, run, attempt):
            raise GateError(f"{name} belongs to a different commit or run.")
    checks = report.get("checks")
    if not isinstance(checks, list) or not checks:
        raise GateError("Report has no checks.")
    states = {}
    for check in checks:
        if not isinstance(check, dict) or not isinstance(check.get("name"), str) or check.get("state") not in STATES:
            raise GateError("Report has an invalid check.")
        states.setdefault(check["name"], set()).add(check["state"])
    seen = set().union(*states.values())
    overall = "failed" if "failed" in seen else "inconclusive" if "inconclusive" in seen else "passed"
    if report.get("state") != overall:
        raise GateError("Report state contradicts its checks.")
    # The harness exits 0, 1 or 2 for passed, failed or inconclusive. Anything else is a crash.
    if type(command.get("exitCode")) is not int or command["exitCode"] != {"passed": 0, "failed": 1, "inconclusive": 2}[overall]:
        raise GateError("Harness exit code contradicts its report.")
    failed = sorted(name for name, found in states.items() if "failed" in found)
    unsettled = {name for name, found in states.items() if "inconclusive" in found}
    def reason(name, state):
        """The harness's own bounded detail, on one line, so the log says why and not just what."""
        found = (check.get("detail") for check in checks if check["name"] == name and check["state"] == state)
        text = " ".join(" ".join(item.split()) for item in found if isinstance(item, str))[:1000]
        return f" ({text})" if text else ""
    problems = [f"Failed: {name}{reason(name, 'failed')}" for name in failed]
    problems += [f"Newly inconclusive: {name}{reason(name, 'inconclusive')}" for name in sorted(unsettled - known)]
    resolved = sorted(name for name in known if states.get(name) == {"passed"})
    return problems, sorted(unsettled & known), resolved


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path.cwd())
    root = parser.parse_args(argv).root
    try:
        known = known_names(read_json(root / "tools/windows_known_inconclusive.json"), os.environ.get("GITHUB_EVENT_NAME"))
        problems, accepted, resolved = evaluate(
            read_json(root / "artifacts/windows-validation/report.json"), read_json(root / "artifacts/ci-logs/smoke.json"), known,
            source=os.environ.get("GITHUB_SHA"), run=os.environ.get("GITHUB_RUN_ID"),
            attempt=int(os.environ.get("GITHUB_RUN_ATTEMPT", "0")))
    except ValueError as error:
        print(f"::error title=Windows checks::{error}")
        return 1
    for problem in problems:
        print(f"::error title=Windows checks::{problem}")
    if accepted:
        print(f"::warning title=Windows checks::{len(accepted)} known inconclusive, not passed: {', '.join(accepted)}")
    if resolved:
        print(f"Known inconclusive checks that passed this time: {', '.join(resolved)}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
