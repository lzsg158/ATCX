"""Produce a deterministic inventory for an ATCX candidate, never publish it."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'installer'))
from build_candidate import NAME, build, version  # noqa: E402

MANIFEST = 'ATCX-manifest.json'
SIGNATURE = MANIFEST + '.p7s'
NOTES = 'RELEASE-NOTES.md'
HEADINGS = ['Changes', 'Compatibility', 'Verification', 'Rollback', 'Outstanding gates']


def digest(path):
    hasher = hashlib.sha256()
    with path.open('rb') as source:
        for block in iter(lambda: source.read(1024 * 1024), b''):
            hasher.update(block)
    return hasher.hexdigest()


def describe(root, tag, commit, previous):
    if not re.fullmatch(r'[0-9a-f]{40}', commit) or commit == '0' * 40:
        raise ValueError('Expected a full lowercase source commit')
    if version(previous) >= version(tag):
        raise ValueError('A new candidate must exceed the previous version')
    for member in (NAME, NOTES):
        target = root / member
        if target.is_symlink() or not target.is_file() or target.stat().st_size <= 0:
            raise ValueError('Invalid or missing installer or release notes')
    if (root / NOTES).stat().st_size > 65536:
        raise ValueError('Oversize release notes')
    notes = (root / NOTES).read_text(encoding='utf-8')
    if notes.splitlines()[0] != f'# ATCX {tag}' or f'Source: {commit}' not in notes.splitlines():
        raise ValueError('Notes do not match this candidate')
    sections = re.split(r'(?m)^## (.+)$', notes)
    if sections[1::2] != HEADINGS or any(not content.strip() for content in sections[2::2]):
        raise ValueError('Release notes must include all required sections')
    if f'Previous: {previous}' not in sections[0].splitlines():
        raise ValueError('Missing rollback baseline')
    package = {'schema': 'atcx-candidate-v1', 'architecture': 'win-x64', 'product': 'ATCX',
               'source': commit, 'version': tag, 'previous': previous,
               'assets': [{'name': member, 'bytes': (root / member).stat().st_size,
                           'sha256': digest(root / member)} for member in (NAME, NOTES)]}
    return (json.dumps(package, sort_keys=True, separators=(',', ':')) + '\n').encode('ascii')


def check(root, tag, commit, previous):
    if root.is_symlink() or not root.is_dir() or getattr(root, 'is_junction', lambda: False)():
        raise ValueError('Expected a plain package directory')
    allowed = {NAME, NOTES, MANIFEST, SIGNATURE}
    for file in root.iterdir():
        if file.name not in allowed or file.is_symlink() or not file.is_file():
            raise ValueError('Unexpected package member')
    path = root / MANIFEST
    if not path.is_file() or path.stat().st_size > 8192 or path.read_bytes() != describe(root, tag, commit, previous):
        raise ValueError('Manifest or candidate mismatch')
    print('Content inventory verified. This does not establish signer trust or release approval.')


def notes_path(tag):
    specific = Path(__file__).with_name(f'notes-{tag}.md')
    return specific if specific.is_file() else Path(__file__).with_name('notes-template.md')


def prepare(root, tag, commit, previous):
    if not re.fullmatch('[0-9a-f]{40}', commit) or commit == '0' * 40 or version(tag) <= version(previous):
        raise ValueError('Invalid release identity')
    build(tag, root)
    notes = notes_path(tag).read_text(encoding='utf-8')
    notes = notes.replace('{version}', tag).replace('{source}', commit).replace('{previous}', previous)
    with (root / NOTES).open('x', encoding='utf-8', newline='\n') as report:
        report.write(notes)
    with (root / MANIFEST).open('xb') as file:
        file.write(describe(root, tag, commit, previous))
    check(root, tag, commit, previous)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('mode', choices=['prepare', 'check', 'inventory'])
    parser.add_argument('root', type=Path)
    parser.add_argument('tag')
    parser.add_argument('commit')
    parser.add_argument('previous')
    a = parser.parse_args()
    params = a.root, a.tag, a.commit, a.previous
    if a.mode == 'prepare':
        prepare(*params)
    elif a.mode == 'inventory':
        # After human review and external Authenticode signing, create a new inventory.
        # Never leave a stale CMS signature looking like current evidence.
        if (a.root / SIGNATURE).exists() or set(os.listdir(a.root)) != {NAME, NOTES}:
            raise ValueError('Use a fresh directory containing only the approved installer and notes')
        content = describe(*params)
        with (a.root / MANIFEST).open('xb') as f:
            f.write(content)
        check(*params)
    else:
        check(*params)
