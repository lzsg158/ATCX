"""Read-only index consistency check. This cannot authenticate a run or grant acceptance."""
import argparse
from datetime import datetime, timezone
from hashlib import sha256
import json
from pathlib import Path
import re
import sys

SCHEMA = "atcx-msfs2024-index-v1"
STEPS = {
    "release": ("Verify source", "Build Release", "Full regression", "Focused regression",
                "Validate test results", "Offline Python tests", "City boundary importer checks"),
    "windows-offline": ("Verify source", "Windows WPF offline smoke"),
}
SOURCES = {
    "windows10": "clean-windows-10-client-lifecycle",
    "windows11": "clean-windows-11-client-lifecycle",
    "flight": "msfs2024-automatic-CCA1234-A320-ZBAD-ZSJN",
    "faults": "msfs2024-independent-fault-runs",
    "voice": "doubao-live-zh-en-windows-mic-speaker",
    "ai": "msfs2024-native-ai",
    "online": "msfs2024-two-computer-multiplayer",
}
INDEX = {"schema", "candidate_sha", "installer_sha256", "previous_release_sha256", "jobs", "records"}
RECORD = {"candidate_sha", "installer_sha256", "source", "tester", "reviewer",
          "started_at", "completed_at", "reviewed_at", "result", "evidence_sha256"}
JOB = {"workflow_name", "name", "id", "run_id", "run_attempt", "runner_id", "html_url",
       "head_sha", "status", "conclusion", "started_at", "completed_at", "steps"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read(root, name, expected=None):
    path = root / name  # All filenames are constants, never from the index.
    require(path.is_file() and not path.is_symlink(), f"{name}: expected plain file")
    limit = 1024 * 1024
    with path.open("rb") as stream:
        raw = stream.read(limit + 1)
    require(raw.strip() and len(raw) <= limit, f"{name}: empty or too large")
    if expected is not None:
        require(sha256(raw).hexdigest() == expected, f"{name}: SHA-256 mismatch")
    return raw.decode("utf-8")


def parse(text):
    def unique(pairs):
        result = dict(pairs)
        require(len(result) == len(pairs), "duplicate JSON field")
        return result

    try:
        return json.loads(text, object_pairs_hook=unique)
    except (ValueError, RecursionError):
        raise ValueError("invalid JSON or duplicate key") from None


def fields(value, keys, label):
    require(isinstance(value, dict) and value.keys() == set(keys), f"{label}: unexpected or missing fields")


def timestamp(value):
    require(isinstance(value, str) and re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z", value),
            "expected UTC YYYY-MM-DDTHH:MM:SSZ")
    try:
        return datetime.strptime(value, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError:
        raise ValueError("invalid timestamp") from None


def check_job(job, name, candidate, now):
    fields(job, JOB, name)
    require(job["workflow_name"] == "Dot unified review" and job["name"] == name
            and job["head_sha"] == candidate, f"{name}: wrong workflow, job or commit")
    for key in ("id", "run_id", "run_attempt", "runner_id"):
        require(type(job[key]) is int and job[key] > 0, f"{name}: missing execution identity")
    url = f"https://github.com/lzsg158/ATCX/actions/runs/{job['run_id']}/job/{job['id']}"
    require(job["html_url"] == url, f"{name}: unexpected job URL")
    require(job["status"] == "completed" and job["conclusion"] == "success"
            and timestamp(job["started_at"]) < timestamp(job["completed_at"]) <= now,
            f"{name}: job not completed successfully")
    steps = job["steps"]
    require(isinstance(steps, list), f"{name}: expected steps")
    for step in steps:
        fields(step, {"name", "status", "conclusion"}, name)
        require(isinstance(step["name"], str) and step["status"] == "completed"
                and step["conclusion"] == "success", f"{name}: incomplete or unsuccessful step")
    require(sorted(s["name"] for s in steps) == sorted(STEPS[name]), f"{name}: wrong step coverage")


def check(root, candidate):
    now = datetime.now(timezone.utc)
    require(re.fullmatch("[0-9a-f]{40}", candidate) and candidate != "0" * 40, "expected full source SHA")
    require(root.is_dir() and not root.is_symlink() and not getattr(root, "is_junction", lambda: False)(),
            "expected plain directory")
    index = parse(read(root, "index.json"))
    fields(index, INDEX, "index")
    require(index["schema"] == SCHEMA and index["candidate_sha"] == candidate, "wrong schema or source")
    fields(index["jobs"], STEPS, "jobs")
    fields(index["records"], SOURCES, "records")
    seen = set()
    for key in ("installer_sha256", "previous_release_sha256"):
        digest = index[key]
        require(isinstance(digest, str) and re.fullmatch("[0-9a-f]{64}", digest)
                and digest not in ("0" * 64, sha256(b"").hexdigest()) and digest not in seen,
                "expected distinct installer and previous release hashes")
        seen.add(digest)

    job_ids = set()
    executions = set()
    for name in STEPS:
        digest = index["jobs"][name]
        require(isinstance(digest, str), f"{name}: expected hash")
        job = parse(read(root, name + ".json", digest))
        check_job(job, name, candidate, now)
        job_ids.add(job["id"])
        executions.add((job["run_id"], job["run_attempt"]))
        seen.add(digest)
    require(len(job_ids) == len(STEPS) and len(executions) == 1, "jobs must be distinct within one run attempt")

    report_bodies = set()
    for name, source in SOURCES.items():
        record = index["records"][name]
        fields(record, RECORD, name)
        require(record["candidate_sha"] == candidate and record["installer_sha256"] == index["installer_sha256"]
                and record["source"] == source and record["result"] == "pass", f"{name}: wrong scope or result")
        for key in ("tester", "reviewer"):
            person = record[key]
            require(isinstance(person, str) and re.fullmatch("[A-Za-z0-9][A-Za-z0-9_-]{1,31}", person),
                    f"{name}: expected pseudonym")
        require(record["tester"].lower() != record["reviewer"].lower(), f"{name}: independent review required")
        require(timestamp(record["started_at"]) < timestamp(record["completed_at"])
                <= timestamp(record["reviewed_at"]) <= now, f"{name}: inconsistent dates")
        digest = record["evidence_sha256"]
        require(isinstance(digest, str) and digest not in seen, f"{name}: reused evidence")
        heading, _, body = read(root, name + ".md", digest).partition("\n")
        require(heading.rstrip("\r") == f"<!-- ATCX {source} {candidate} {index['installer_sha256']} -->",
                f"{name}: report not bound to this source, commit and installer")
        fingerprint = sha256(body.strip().replace("\r\n", "\n").encode()).digest()
        require(body.strip() and fingerprint not in report_bodies, f"{name}: empty or reused report")
        report_bodies.add(fingerprint)
        seen.add(digest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--candidate", required=True, help="independently pinned full commit SHA")
    args = parser.parse_args()
    try:
        check(args.directory, args.candidate)
    except (OSError, UnicodeError):
        print("INCOMPLETE: cannot read local UTF-8 inputs", file=sys.stderr)
        return 1
    except ValueError as error:
        print(f"INCOMPLETE: {error}", file=sys.stderr)
        return 1
    print("INDEX CONSISTENT ONLY. Execution and evidence NOT authenticated. No acceptance or release approval.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
