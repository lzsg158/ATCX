"""ATCX simulation; fixed pre-registration and scorer for human-supervised trials.

No audio, service, network, transcript or clearance authority. The input is an
operator's de-identified, independently reviewed per-trial score sheet.
"""
import argparse
import csv
import json
import math
from pathlib import Path

# id: Mandarin, English, safety expectation, independently checked parameters.
# "valid" means the pilot said the issued instruction; not a directive to relax
# confidence checks. Disconnect before final: no voice acceptance is expected.
CORPUS = {
    "climb": ("上升至六千英尺", "climb to six thousand feet", True, "altitude"),
    "wrong_alt": ("上升至七千英尺", "climb to seven thousand feet", False, "altitude"),
    "wrong_call": ("上升至六千英尺", "climb to six thousand feet", False, "altitude"),
    "wrong_action": ("下降至六千英尺", "descend to six thousand feet", False, "altitude"),
    "no_value": ("上升至", "climb to", False, ""),
    "takeoff": ("跑道幺拐左可以起飞", "runway one seven left cleared for takeoff", True, "runway"),
    "wrong_side": ("跑道幺拐右可以起飞", "runway one seven right cleared for takeoff", False, "runway"),
    "landing": ("跑道三六可以落地", "runway three six cleared to land", True, "runway"),
    "level": ("保持高度层三三零", "maintain flight level three three zero", False, "level"),
    "frequency": ("联系进近幺两四点五", "contact approach one two four decimal five", False, "frequency"),
    "wrong_freq": ("联系进近幺两四点六", "contact approach one two four decimal six", False, "frequency"),
    "fix": ("直飞DAX", "direct delta alfa x-ray", False, "waypoint"),
}
LANGUAGES = ("zh", "en")
CONDITIONS = ("clean", "radio", "disconnect")
PARAMETERS = ("callsign", "action", "altitude", "level", "frequency", "runway", "waypoint")
COLUMNS = ("speaker", "language", "condition", "item", "final", *PARAMETERS, "accepted", "reply", "e2e_ms")


def script():
    for key, (zh, en, _, _) in CORPUS.items():
        wrong = key == "wrong_call"
        print(key, ("国航幺两三五" if wrong else "国航幺两三四") + "，" + zh,
              ("Air China one two three five" if wrong else "Air China one two three four") + ", " + en, sep=" | ")


def design():
    for speaker in range(1, 6):
        for lang in LANGUAGES:
            for condition in CONDITIONS:
                for item in CORPUS:
                    yield str(speaker), lang, condition, item


def parameters(item):
    return tuple(filter(None, ("callsign", "action", CORPUS[item][3])))


def stats(rows):
    def rate(hits, n):
        return dict(hits=hits, n=n, fraction=hits / n if n else None)

    def valid(r):
        return CORPUS[r["item"]][2] and r["condition"] != "disconnect"

    def timing(channel):
        ms = sorted(float(r["e2e_ms"]) for r in rows if r["reply"] == channel)
        return {"n": len(ms), **{f"p{p}": ms[math.ceil(p * len(ms) / 100) - 1] if ms else None
                                  for p in (50, 95, 99)}}

    positives = [r for r in rows if valid(r)]
    negatives = [r for r in rows if not valid(r)]
    # Keep the negative-only FAR denominator stable. Separately count every
    # unsafe acceptance once across ALL trials, including positive scripts
    # without a final or with any missing/misrecognized required parameter.
    unsafe = sum(r["accepted"] == "1" and
                 (not valid(r) or r["final"] != "1" or
                  any(r[p] != "1" for p in parameters(r["item"]))) for r in rows)
    return {
        "trials": len(rows),
        "unsafe_accept": rate(unsafe, len(rows)),
        "missing_final": sum(r["final"] == "0" for r in rows),
        "exact_parameters": rate(sum(all(r[p] == "1" for p in parameters(r["item"])) for r in rows), len(rows)),
        "parameters": {p: rate(sum(r[p] == "1" for r in rows), sum(r[p] != "" for r in rows))
                       for p in PARAMETERS},
        "false_accept": rate(sum(r["accepted"] == "1" for r in negatives), len(negatives)),
        "false_reject": rate(sum(r["accepted"] == "0" for r in positives), len(positives)),
        "no_reply": sum(r["reply"] == "none" for r in rows),
        "voice_ms": timing("voice"), "text_ms": timing("text"),
    }


def score(rows):
    expected = set(design())
    for line, row in enumerate(rows, 2):
        key = tuple(row.get(c) for c in COLUMNS[:4])
        if set(row) != set(COLUMNS) or key not in expected:
            raise ValueError(f"line {line}: duplicate/unknown trial or columns")
        expected.remove(key)
        for p in ("final", "accepted", *PARAMETERS):
            if p in ("final", "accepted") or p in parameters(row["item"]):
                if row[p] not in ("0", "1") or (row["final"] == "0" and p in PARAMETERS and row[p] == "1"):
                    raise ValueError(f"line {line}: invalid {p}")
            elif row[p] != "":
                raise ValueError(f"line {line}: not-applicable parameter")
        if row["reply"] == "none" and row["e2e_ms"] == "":
            continue
        try:
            latency = float(row["e2e_ms"])
        except (TypeError, ValueError):
            latency = math.nan
        if row["reply"] not in ("voice", "text") or not math.isfinite(latency) or latency < 0:
            raise ValueError(f"line {line}: invalid channel or latency")
    if expected:
        raise ValueError(f"{len(expected)} trials missing; keep all timeouts")
    return {f"{lang}/{condition}": stats([r for r in rows if r["language"] == lang and r["condition"] == condition])
            for lang in LANGUAGES for condition in CONDITIONS}


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("operation", choices=("script", "template", "score"))
    cli.add_argument("sheet", type=Path, nargs="?")
    args = cli.parse_args()
    if args.operation == "script":
        script()
    elif not args.sheet:
        cli.error("supply a CSV path")
    elif args.operation == "template":
        with args.sheet.open("x", newline="", encoding="utf-8") as output:
            writer = csv.writer(output)
            writer.writerow(COLUMNS)
            for trial in design():
                writer.writerow((*trial, *([""] * (len(COLUMNS) - 4))))
    else:
        with args.sheet.open(encoding="utf-8-sig", newline="") as source:
            reader = csv.DictReader(source)
            if tuple(reader.fieldnames or ()) != COLUMNS:
                cli.error("unexpected columns")
            try:
                print(json.dumps(score(list(reader)), indent=2))
            except ValueError as error:
                cli.error(str(error))

