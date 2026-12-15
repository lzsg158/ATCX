"""Build a private self-contained ATCX candidate. Never sign or publish here."""
import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
NAME = 'ATCX-Setup.exe'
APP = 'ATCX.Desktop.exe'


def version(text):
    if not re.fullmatch(r'(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}', text):
        raise ValueError('Use three canonical decimal version components')
    parts = tuple(map(int, text.split('.')))
    if any(v > 65534 for v in parts) or parts == (0, 0, 0):
        raise ValueError('Not a valid application file version')
    return parts


def check_payload(folder):
    if folder.is_symlink() or not folder.is_dir():
        raise ValueError('Missing publish directory')
    required = {APP, 'ATCX.Desktop.dll', 'ATCX.Desktop.runtimeconfig.json', 'coreclr.dll', 'hostfxr.dll'}
    for path in folder.rglob('*'):
        if path.is_symlink() or getattr(path, 'is_junction', lambda: False)():
            raise ValueError('Publish path must not contain links')
        if path.is_dir():
            continue
        name = path.name.lower()
        if (not path.is_file() or name.startswith('.env') or name == 'simconnect.dll'
                or name.endswith(('.pfx', '.pem', '.key', '.p12', '.snk', '.pdb'))):
            raise ValueError('Unexpected private, SDK, debug or unsupported file')
        if path.parent == folder and path.stat().st_size:
            required.discard(path.name)
    if required:
        raise ValueError('Missing self-contained components: ' + ', '.join(sorted(required)))


def compiler():
    for candidate in (shutil.which('ISCC.exe'),
                      Path(os.environ.get('ProgramFiles(x86)', '')) / 'Inno Setup 6/ISCC.exe',
                      Path(os.environ.get('ProgramFiles', '')) / 'Inno Setup 6/ISCC.exe'):
        if candidate and Path(candidate).is_file():
            return str(candidate)
    raise RuntimeError('Inno Setup 6.3+ is required')


def build(tag, destination):
    version(tag)
    if os.name != 'nt':
        raise RuntimeError('Windows x64 build host required')
    iscc = compiler()
    # Refuse to overwrite an existing version or pick up stale workspace output.
    destination.mkdir(parents=True, exist_ok=False)
    with tempfile.TemporaryDirectory(prefix='atcx-build-') as scratch:
        root = Path(scratch)
        (root / 'installer').mkdir()
        target = root / 'installer/ATCX.iss'
        shutil.copyfile(ROOT / 'installer/ATCX.iss', target)
        subprocess.run(['dotnet', 'publish', str(ROOT / 'src/ATCX.Desktop/ATCX.Desktop.csproj'),
                        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
                        '-p:PublishSingleFile=false', '-p:DebugType=None', '-p:DebugSymbols=false',
                        '-p:Version=' + tag, '-o', str(root / 'publish')], check=True)
        check_payload(root / 'publish')
        subprocess.run([iscc, '/DAppVersion=' + tag, str(target)], check=True)
        package = root / 'artifacts' / NAME
        if not package.is_file() or package.stat().st_size < 1:
            raise RuntimeError('Inno Setup produced no installer')
        shutil.copyfile(package, destination / NAME)
    return destination / NAME


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('tag')
    parser.add_argument('destination', type=Path)
    args = parser.parse_args()
    print(build(args.tag, args.destination))
