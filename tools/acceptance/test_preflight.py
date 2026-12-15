"""Synthetic data only. A structurally consistent index can still be entirely fictitious."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import preflight as pf


SHA = "ab" * 20
START = "2025-01-01T01:00:00Z"
END = "2025-01-01T02:00:00Z"


class IndexTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.index = dict(schema=pf.SCHEMA, candidate_sha=SHA, installer_sha256="cd" * 32,
                          previous_release_sha256="ef" * 32, jobs={}, records={})
        for number, (name, steps) in enumerate(pf.STEPS.items(), 1):
            job = dict(name=name, id=number, run_id=1, run_attempt=1, runner_id=99,
                       workflow_name="Dot unified review", head_sha=SHA, status="completed",
                       html_url=f"https://github.com/lzsg158/ATCX/actions/runs/1/job/{number}",
                       conclusion="success", started_at=START, completed_at=END,
                       steps=[dict(name=s, status="completed", conclusion="success") for s in steps])
            self.index["jobs"][name] = self.write(name + ".json", json.dumps(job))
        for name, source in pf.SOURCES.items():
            self.index["records"][name] = dict(candidate_sha=SHA, installer_sha256="cd" * 32,
                                               source=source, tester="fixture1", reviewer="fixture2",
                                               started_at=START, completed_at=END, reviewed_at=END,
                                               result="pass", evidence_sha256=self.report(name, source))
        self.save()

    def write(self, name, text):
        data = text.encode()
        (self.root / name).write_bytes(data)
        return sha256(data).hexdigest()

    def report(self, name, source, body=None):
        return self.write(name + ".md", f"<!-- ATCX {source} {SHA} {'cd' * 32} -->\n"
                          + (f"Fixture only: {name}" if body is None else body))

    def save(self):
        self.write("index.json", json.dumps(self.index))

    def reject(self):
        self.save()
        with self.assertRaises(ValueError):
            pf.check(self.root, SHA)

    def test_cli_never_approves_even_a_complete_index(self):
        args = [sys.executable, "-B", pf.__file__, str(self.root), "--candidate", SHA]
        result = subprocess.run(args, text=True, capture_output=True)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("NOT authenticated", result.stdout)
        self.assertIn("No acceptance or release approval", result.stdout)
        self.write("index.json", '{"sensitive-test-value":')
        result = subprocess.run(args, text=True, capture_output=True)
        self.assertEqual(1, result.returncode)
        self.assertNotIn("sensitive-test-value", result.stderr + result.stdout)

    def test_independent_candidate_pin(self):
        for value in (SHA[:8], SHA.upper(), "0" * 40, "f" * 40):
            with self.subTest(value=value), self.assertRaises(ValueError):
                pf.check(self.root, value)
        self.index["candidate_sha"] = "f" * 40
        self.reject()

    def test_previous_release_not_missing_or_same_installer(self):
        for value in (None, "ab", "0" * 64, "cd" * 32, sha256(b"").hexdigest()):
            self.index["previous_release_sha256"] = value
            self.reject()

    def test_each_real_record_required_even_with_ci(self):
        records = self.index["records"]
        for name in list(records):
            saved = records.pop(name)
            self.reject()
            records[name] = saved

    def test_explicit_synthetic_or_instructor_is_not_a_real_run(self):
        record = self.index["records"]["flight"]
        for value in ("synthetic", "training", "instructor", "msfs2020", "windows-offline"):
            record["source"] = value
            self.reject()

    def test_independent_identity_dates_result_and_candidate(self):
        record = self.index["records"]["voice"]
        for key, value in (("reviewer", "FIXTURE1"), ("tester", " "), ("reviewer", None),
                           ("result", "pending"), ("result", False), ("started_at", END),
                           ("started_at", "2025-02-30T00:00:00Z"), ("reviewed_at", START),
                           ("reviewed_at", "2999-01-01T01:00:00Z"), ("reviewed_at", END[:-1]),
                           ("candidate_sha", "3" * 40), ("installer_sha256", "2" * 64),
                           ("evidence_sha256", None)):
            original, record[key] = record[key], value
            with self.subTest(key=key, value=value):
                self.reject()
            record[key] = original

    def test_executed_ci_both_jobs_required(self):
        self.index["jobs"].pop("windows-offline")
        self.reject()

    def test_ci_reject_queued_skipped_mismatched_or_partial_job_even_with_matching_digest(self):
        job = json.loads((self.root / "windows-offline.json").read_bytes())
        for key, value in (("run_attempt", 2), ("runner_id", None), ("runner_id", True),
                           ("head_sha", "a" * 40), ("status", "queued"), ("conclusion", "skipped"),
                           ("workflow_name", "Other"), ("completed_at", START),
                           ("html_url", job["html_url"] + "?x=1"), ("steps", job["steps"][:-1]),
                           ("steps", [*job["steps"], job["steps"][0]]),
                           ("steps", [job["steps"][0], dict(job["steps"][1], conclusion="skipped")])):
            with self.subTest(key=key):
                text = json.dumps({**job, key: value})
                self.index["jobs"]["windows-offline"] = self.write("windows-offline.json", text)
                self.reject()

    def test_bytes_must_match(self):
        for name in ("release.json", "voice.md"):
            path = self.root / name
            data = path.read_bytes()
            path.write_bytes(data + b" ")
            self.reject()
            path.write_bytes(data)

    def test_empty_reused_or_relabelled_reports(self):
        record = self.index["records"]["online"]
        for source, body in ((record["source"], "  "), (record["source"], "Fixture only: ai\r\n"),
                             ("synthetic", "Fixture only: online")):
            record["evidence_sha256"] = self.report("online", source, body)
            self.reject()

    def test_closed_schema_and_duplicate_keys(self):
        text = json.dumps(self.index)
        self.write("index.json", '{"schema":"synthetic",' + text[1:])
        with self.assertRaises(ValueError):
            pf.check(self.root, SHA)
        self.index["records"]["ai"]["synthetic"] = True
        self.reject()

    def test_bounded_regular_files_only(self):
        self.write("index.json", " " * (1024 * 1024) + json.dumps(self.index))
        with self.assertRaises(ValueError):
            pf.check(self.root, SHA)
        self.save()
        (self.root / "flight.md").unlink()
        self.reject()
        try:
            (self.root / "flight.md").symlink_to(self.root / "voice.md")
        except OSError:
            self.skipTest("symlinks unavailable")
        with self.assertRaisesRegex(ValueError, "plain file"):
            pf.check(self.root, SHA)
