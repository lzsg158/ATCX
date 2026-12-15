import tempfile
import unittest
from pathlib import Path
from build_candidate import APP, check_payload, version, ROOT
from lifecycle import expected_rollback, run


class InstallerTests(unittest.TestCase):
    def test_registry_and_directory_policy(self):
        recipe = (ROOT / 'installer/ATCX.iss').read_text(encoding='utf-8-sig')
        self.assertIn('PrivilegesRequired=lowest', recipe)
        self.assertIn('VersionInfoVersion={#AppVersion}.0', recipe)
        self.assertIn('ComparePackedVersion(TargetPacked, CurrentPacked)', recipe)
        self.assertIn(r'DestDir: "{app}\versions\{#AppVersion}"', recipe)
        self.assertNotIn('[UninstallDelete]', recipe)

    def test_version_limits(self):
        self.assertLess(version('1.9.9'), version('1.10.0'))
        for bad in ['0.0.0', 'v1.2.3', '1.2', '1.2.3.4', '1.2.03', '1.2.65535',
                    '1.2.3-beta', '1.2.3\n', '../1.0.0', '1.0.-4', '１.2.3', '1.2.3/OTHER']:
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                version(bad)

    def test_upgrade_repair_and_rollback_contract(self):
        self.assertTrue(expected_rollback('', '', '1.0.0', ''))
        self.assertTrue(expected_rollback('1.0.0', '', '1.1.0', ''))
        self.assertTrue(expected_rollback('1.1.0', '1.0.0', '1.1.0', ''))
        self.assertTrue(expected_rollback('1.1.0', '1.0.0', '1.0.0', '1.1.0'))
        for old, previous, new, request in [
                ('1.1.0', '1.0.0', '1.0.0', ''), ('1.1.0', '1.0.0', '1.0.0', '1.2.0'),
                ('1.1.0', '1.0.0', '0.8.1', '1.1.0'), ('1.1.0', '2.0.0', '2.1.0', ''),
                ('1.1.0', '', '1.0.0', '1.1.0'), ('', '', '1.0.0', '1.1.0')]:
            self.assertFalse(expected_rollback(old, previous, new, request))

    def test_reject_missing_or_private_payload(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            with self.assertRaises(ValueError):
                check_payload(root)
            for item in [APP, 'ATCX.Desktop.dll', 'ATCX.Desktop.runtimeconfig.json', 'coreclr.dll', 'hostfxr.dll']:
                (root / item).write_bytes(b'fixture')
            check_payload(root)
            nested = root / 'nested'
            nested.mkdir()
            for name in ['SimConnect.dll', 'signing.PFX', '.env.local', 'secret.key', 'test.PDB']:
                path = nested / name
                path.write_bytes(b'not genuine secrets')
                with self.assertRaises(ValueError):
                    check_payload(root)
                path.unlink()

    def test_smoke_refuses_non_disposable_machine(self):
        from unittest.mock import patch
        with patch.dict('os.environ', {'GITHUB_ACTIONS': 'false'}):
            with self.assertRaises(RuntimeError):
                run()
