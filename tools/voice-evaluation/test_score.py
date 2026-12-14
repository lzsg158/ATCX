import unittest
from score import COLUMNS, CORPUS, design, parameters, score


def synthetic():
    rows = []
    for key in design():
        row = dict.fromkeys(COLUMNS, "")
        row.update(zip(COLUMNS, key))
        row.update(final="1", accepted=str(int(CORPUS[key[3]][2] and key[2] != "disconnect")),
                   reply="voice", e2e_ms=str(len(rows) % 12 + 1))
        row.update(dict.fromkeys(parameters(key[3]), "1"))
        rows.append(row)
    return rows


class VoiceScoreTests(unittest.TestCase):
    def test_fixed_matrix_latency_and_denominators(self):
        result = score(synthetic())
        self.assertEqual(len(result), 6)
        clean = result["en/clean"]
        self.assertEqual(clean["voice_ms"], dict(n=60, p50=6, p95=12, p99=12))
        self.assertEqual(clean["false_reject"]["n"], 15)
        self.assertEqual(clean["false_accept"]["n"], 45)
        self.assertEqual(clean["parameters"]["frequency"]["n"], 10)
        self.assertIsNone(result["zh/disconnect"]["false_reject"]["fraction"])
        self.assertEqual(result["zh/disconnect"]["false_accept"]["n"], 60)

    def test_no_voice_sample_disappears_from_denominators(self):
        rows = synthetic()
        rows[0].update(final="0", callsign="0", action="0", altitude="0", accepted="0", reply="none", e2e_ms="")
        rows[1].update(accepted="1", reply="text", e2e_ms="500")
        result = score(rows)["zh/clean"]
        self.assertEqual(result["false_accept"]["hits"], 1)
        self.assertEqual(result["false_reject"]["hits"], 1)
        self.assertEqual(result["voice_ms"]["n"], 58)
        self.assertEqual(result["text_ms"]["p95"], 500)
        self.assertEqual(result["no_reply"], 1)
        self.assertEqual(result["parameters"]["altitude"]["fraction"], 19 / 20)

    def test_reject_omitted_duplicated_and_malformed_trials(self):
        rows = synthetic()
        for trial in (rows[:-1], rows + [rows[0]]):
            with self.assertRaises(ValueError):
                score(trial)
        for change in (dict(e2e_ms="nan"), dict(e2e_ms="-1"), dict(runway="1"), dict(final="0"),
                       dict(reply="none"), dict(callsign=""), dict(accepted="x"), dict(extra="unknown")):
            with self.assertRaises(ValueError):
                score([{**rows[0], **change}, *rows[1:]])

    def test_unsafe_accept_without_any_final(self):
        rows = synthetic()
        rows[0].update(final="0", callsign="0", action="0", altitude="0", accepted="1")
        clean = score(rows)["zh/clean"]
        self.assertEqual(clean["unsafe_accept"], dict(hits=1, n=60, fraction=1 / 60))
        self.assertEqual(clean["false_accept"]["hits"], 0)  # negative corpus only

    def test_unsafe_accept_with_missing_required_parameter(self):
        for field in ("action", "altitude", "callsign", "runway"):
            with self.subTest(field=field):
                rows = synthetic()
                row = next(r for r in rows if r[field] == "1" and r["accepted"] == "1")
                row[field] = "0"
                clean = score(rows)["zh/clean"]
                self.assertEqual(clean["unsafe_accept"]["hits"], 1)
                row["accepted"] = "0"
                self.assertEqual(score(rows)["zh/clean"]["unsafe_accept"]["hits"], 0)

    def test_unsafe_accept_includes_negatives_once_and_any_disconnect(self):
        rows = synthetic()
        rows[1].update(final="0", callsign="0", action="0", altitude="0", accepted="1")
        next(r for r in rows if r["condition"] == "disconnect")["accepted"] = "1"
        result = score(rows)
        self.assertEqual(result["zh/clean"]["unsafe_accept"]["hits"], 1)
        self.assertEqual(result["zh/disconnect"]["unsafe_accept"]["hits"], 1)
        self.assertEqual(result["en/radio"]["unsafe_accept"]["hits"], 0)
