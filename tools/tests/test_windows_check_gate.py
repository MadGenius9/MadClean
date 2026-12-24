import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("windows_check_gate", ROOT / "tools/windows_check_gate.py")
g = importlib.util.module_from_spec(spec)
spec.loader.exec_module(g)
CONTEXT = {"source": "a" * 40, "run": "100", "attempt": 1}
IDENTITY = {"sourceCommit": "a" * 40, "runId": "100", "runAttempt": 1}


def documents(*checks):
    states = [state for _, state in checks]
    overall = next((s for s in ("failed", "inconclusive") if s in states), "passed")
    report = {**IDENTITY, "state": overall, "checks": [{"name": n, "state": s, "detail": ""} for n, s in checks]}
    return report, {**IDENTITY, "exitCode": {"passed": 0, "failed": 1, "inconclusive": 2}[overall]}


class WindowsCheckGateTests(unittest.TestCase):
    def test_known_inconclusive_is_accepted_but_still_listed(self):
        self.assertEqual(([], ["known"], []), g.evaluate(*documents(("ok", "passed"), ("known", "inconclusive")), {"known"}, **CONTEXT))

    def test_new_inconclusive_and_failed_checks_are_problems(self):
        problems, _, _ = g.evaluate(*documents(("known", "failed"), ("new", "inconclusive")), {"known"}, **CONTEXT)
        self.assertEqual(["Failed: known", "Newly inconclusive: new"], problems)

    def test_the_recorded_reason_is_shown_on_one_line(self):
        report, command = documents(("ok", "passed"), ("new", "inconclusive"))
        report["checks"][1]["detail"] = "cleanup\n::error::unconfirmed"
        problems, _, _ = g.evaluate(report, command, set(), **CONTEXT)
        self.assertEqual(["Newly inconclusive: new (cleanup ::error::unconfirmed)"], problems)

    def test_known_check_that_now_passes_is_reported(self):
        self.assertEqual(([], [], ["known"]), g.evaluate(*documents(("known", "passed")), {"known"}, **CONTEXT))

    def test_crash_exit_code_and_contradictory_state_are_rejected(self):
        report, command = documents(("known", "inconclusive"))
        for code in (0, 1, 3, -1073741819, None, True):
            with self.subTest(code=code), self.assertRaises(g.GateError):
                g.evaluate(report, {**command, "exitCode": code}, {"known"}, **CONTEXT)
        with self.assertRaises(g.GateError):
            g.evaluate({**report, "state": "passed"}, command, {"known"}, **CONTEXT)

    def test_evidence_from_another_run_or_without_checks_is_rejected(self):
        report, command = documents(("ok", "passed"))
        for bad in (({**report, "runId": "99"}, command), (report, {**command, "sourceCommit": "b" * 40}), ({**report, "checks": []}, command)):
            with self.assertRaises(g.GateError):
                g.evaluate(*bad, set(), **CONTEXT)

    def test_pull_request_entries_only_apply_to_pull_requests(self):
        document = {"always": {"a": "reason"}, "pullRequestOnly": {"b": "reason"}}
        self.assertEqual({"a"}, g.known_names(document, "push"))
        self.assertEqual({"a", "b"}, g.known_names(document, "pull_request"))
        with self.assertRaises(g.GateError):
            g.known_names({"always": {"a": " "}, "pullRequestOnly": {}}, "push")

    def test_command_exit_status_with_repository_list(self):
        environment = {"GITHUB_SHA": "a" * 40, "GITHUB_RUN_ID": "100", "GITHUB_RUN_ATTEMPT": "1", "GITHUB_EVENT_NAME": "push"}
        listed = "defender-scan-history-contract"
        for checks, expected in ((((listed, "inconclusive"),), 0), (((listed, "failed"),), 1), ((("other", "inconclusive"),), 1), (None, 1)):
            with self.subTest(checks=checks), tempfile.TemporaryDirectory() as folder, patch.dict(os.environ, environment):
                root = Path(folder)
                for name in ("tools", "artifacts/windows-validation", "artifacts/ci-logs"):
                    (root / name).mkdir(parents=True)
                (root / "tools/windows_known_inconclusive.json").write_text((ROOT / "tools/windows_known_inconclusive.json").read_text())
                if checks:
                    report, command = documents(*checks)
                    (root / "artifacts/windows-validation/report.json").write_text(json.dumps(report))
                    (root / "artifacts/ci-logs/smoke.json").write_text(json.dumps(command))
                with contextlib.redirect_stdout(io.StringIO()):
                    self.assertEqual(expected, g.main(["--root", str(root)]))

    def test_workflow_always_follows_the_harness_with_the_gate(self):
        workflow = (ROOT / ".github/workflows/windows.yml").read_text()
        self.assertRegex(workflow, re.compile(r"ci_command\.py smoke -- [^\n]+\n      - name: [^\n]+\n        run: python tools/windows_check_gate\.py\n"))


if __name__ == "__main__":
    unittest.main()
