"""Run the Release CLI through its public entry point. All geometry is synthetic."""
import csv
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
DLL = HERE / "bin/Release/net8.0/ATCX.CityBoundaryImport.dll"
ROSTER = HERE.parents[1] / "src/ATCX.Core/Acc/SimulatedCities.csv"


def box(x, y, width=1):
    return [[x, y], [x + width, y], [x + width, y + width], [x, y + width], [x, y]]


def feature(key, *rings):
    return {"type": "Feature", "properties": {"key": key, "city_id": "must be ignored"},
            "geometry": {"type": "Polygon", "coordinates": list(rings)}}


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


class ImportTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.directory = Path(folder.name)
        self.out = self.directory / "new.geojson"
        self.rows = [feature("a", box(0, 0)), feature("b", box(1, 0))]
        self.data = {"type": "FeatureCollection", "features": self.rows}
        self.manifest = {
            "reviewRef": "synthetic-test", "idProperty": "key",
            "mapping": {"a": "CN-120000", "b": "CN-110000"},
            "atcx": {"source": "https://example.org/test", "license": "Synthetic fixture",
                     "version": "t1", "crs": "WGS84",
                     "effectiveUtc": "2000-01-01T00:00:00Z", "expiresUtc": "2099-01-01T00:00:00Z"}
        }

    def invoke(self, partial=True, raw=None, sha=None, duplicate=False):
        source = raw if raw is not None else json.dumps(self.data).encode()
        self.manifest["sha256"] = sha or digest(source)
        review = json.dumps(self.manifest).encode()
        if duplicate:
            review = b'{"mapping":{},' + review[1:]
        (self.directory / "source").write_bytes(source)
        (self.directory / "review").write_bytes(review)
        args = ["dotnet", DLL, "source", "review", self.out]
        if partial:
            args.append("--allow-partial")
        return subprocess.run(args, cwd=self.directory, capture_output=True, timeout=45)

    def rejects(self, **kwargs):
        p = self.invoke(**kwargs)
        self.assertEqual(p.returncode, 1, p)
        self.assertIn(b"Import failed:", p.stderr)
        self.assertFalse(self.out.exists())
        self.assertFalse(list(self.directory.glob("*.tmp")))

    def accepts(self, **kwargs):
        p = self.invoke(**kwargs)
        self.assertEqual(p.returncode, 0, p)
        audit = json.loads(p.stdout)
        self.assertEqual(audit["outputSha256"], digest(self.out.read_bytes()))
        self.assertEqual(audit["reviewSha256"], digest((self.directory / "review").read_bytes()))
        self.assertEqual(audit["inputSha256"], digest((self.directory / "source").read_bytes()))
        return audit

    def test_full_roster_and_many_shared_edges(self):
        with ROSTER.open(encoding="utf-8") as f:
            cities = [row["city_id"] for row in csv.DictReader(f)]
        self.assertEqual(len(cities), 720)
        self.rows[:] = [feature(str(i), box(i % 30, i // 30)) for i in range(len(cities))]
        self.manifest["mapping"] = {str(i): v for i, v in enumerate(cities)}
        audit = self.accepts(partial=False)
        self.assertEqual((audit["count"], audit["missing"]), (720, []))

    def test_strict_default_and_explicit_partial_deterministic(self):
        self.rejects(partial=False)
        audit = self.accepts()
        self.assertEqual((audit["count"], len(audit["missing"])), (2, 718))
        self.assertIn("TW-001", audit["missing"])
        first = self.out.read_bytes()
        self.assertEqual([row["properties"] for row in json.loads(first)["features"]],
                         [{"city_id": "CN-110000"}, {"city_id": "CN-120000"}])
        self.out = self.directory / "other.geojson"
        self.rows.reverse()
        self.accepts()
        self.assertEqual(first, self.out.read_bytes())

    def test_no_overwrite(self):
        self.out.write_bytes(b"previous")
        p = self.invoke()
        self.assertEqual(p.returncode, 1)
        self.assertEqual(self.out.read_bytes(), b"previous")
        self.assertFalse(list(self.directory.glob("*.tmp")))

    def test_wrong_digest_and_duplicate_fields(self):
        self.rejects(sha="0" * 64)
        self.rejects(duplicate=True)
        self.rejects(raw=b'{"features":[],' + json.dumps(self.data).encode()[1:])

    def test_mappings(self):
        for mapping in [{"a": "CN-110000"}, {"a": "CN-110000", "c": "CN-120000"},
                        {"a": "CN-110000", "b": "CN-110000"}, {"a": "cn-110000", "b": "CN-120000"},
                        {"a": "XX", "b": "CN-120000"}]:
            with self.subTest(mapping=mapping):
                self.manifest["mapping"] = mapping
                self.rejects()

    def test_duplicate_source_id(self):
        self.rows[1]["properties"]["key"] = "a"
        self.rejects()

    def test_metadata_and_source_crs(self):
        self.data["crs"] = "other"
        self.rejects()
        del self.data["crs"]
        for k, v in [("expiresUtc", "2001-01-01T00:00:00Z"), ("effectiveUtc", "2098-01-01T00:00:00Z"),
                     ("source", "https://example.org/test?token=1"), ("crs", "GCJ02"), ("license", "")]:
            with self.subTest(k=k):
                orig = self.manifest["atcx"][k]
                self.manifest["atcx"][k] = v
                self.rejects()
                self.manifest["atcx"][k] = orig

    def test_importer_rejects_invalid_rings(self):
        for ring in [box(0, 0)[:-1], box(180, 20), box(12, 90),
                     [[0, 0], [1, 1], [1, 0], [0, 1], [0, 0]]]:
            self.rows[0] = feature("a", ring)
            self.rejects()

    def test_identical_containment_and_thin_overlap(self):
        for ring in [box(0, 0), box(0.2, 0.2, 0.5), box(0.99999, 0)]:
            self.rows[1] = feature("b", ring)
            self.rejects()

    def test_hole_occupied_by_child_and_disjoint_multipart(self):
        self.rows[0]["geometry"] = {
            "type": "MultiPolygon", "coordinates": [[box(-1, -1, 4), box(1, 0)], [box(5, 5)]]}
        self.accepts()


if __name__ == "__main__":
    unittest.main()
