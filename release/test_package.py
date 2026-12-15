import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path
import package as p


class PackagingTests(unittest.TestCase):
    def setUp(self):
        workspace = tempfile.TemporaryDirectory()
        self.addCleanup(workspace.cleanup)
        self.root = Path(workspace.name) / 'staged'
        self.args = self.root, '1.2.3', 'a' * 40, '1.2.2'

        def fake_build(tag, root):
            root.mkdir()
            (root / p.NAME).write_bytes(b'dummy, not executable')

        with patch.object(p, 'build', fake_build):
            p.prepare(*self.args)

    def test_version_specific_release_notes_are_selected(self):
        self.assertEqual(p.notes_path('0.2.0').name, 'notes-0.2.0.md')
        self.assertEqual(p.notes_path('1.2.3').name, 'notes-template.md')

    def test_deterministic_inventory(self):
        first = p.describe(*self.args)
        self.assertEqual(first, p.describe(*self.args))
        self.assertEqual((self.root / p.MANIFEST).read_bytes(), first)
        self.assertNotIn(str(self.root).encode(), first)

    def test_new_release_cannot_repeat_version(self):
        for old in ['1.2.3', '1.2.4', '01.2.3']:
            with self.assertRaises(ValueError):
                p.check(*self.args[:3], old)

    def test_commit_and_version_must_match(self):
        for source in ['b' * 40, '0' * 40, 'a' * 7, 'A' * 40]:
            with self.assertRaises(ValueError):
                p.check(self.root, '1.2.3', source, '1.2.2')
        with self.assertRaises(ValueError):
            p.check(self.root, '1.2.4', self.args[2], '1.2.2')

    def test_altered_members(self):
        for name in [p.NAME, p.NOTES, p.MANIFEST]:
            with self.subTest(name=name):
                member = self.root / name
                content = member.read_bytes()
                member.write_bytes(content + b'!')
                with self.assertRaises(ValueError):
                    p.check(*self.args)
                member.write_bytes(content)

    def test_missing_member(self):
        (self.root / p.NAME).unlink()
        with self.assertRaises(ValueError):
            p.check(*self.args)

    def test_unlisted_file(self):
        (self.root / 'stale.dll').write_bytes(b'stale')
        with self.assertRaises(ValueError):
            p.check(*self.args)

    def test_no_empty_or_unreviewed_section(self):
        notes = self.root / p.NOTES
        notes.write_text(notes.read_text(encoding='utf-8').replace('## Rollback', '## Unknown'), encoding='utf-8')
        with self.assertRaises(ValueError):
            p.describe(*self.args)

    def test_notes_use_msfs_2024_only_for_current_acceptance(self):
        notes = (self.root / p.NOTES).read_text(encoding='utf-8')
        self.assertIn('MSFS 2024', notes)
        self.assertNotIn('MSFS 2020', notes)

    def test_no_overwrite(self):
        with patch.object(p, 'build', side_effect=FileExistsError):
            with self.assertRaises(FileExistsError):
                p.prepare(*self.args)
