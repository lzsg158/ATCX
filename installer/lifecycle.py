"""Run only on a dedicated disposable GitHub-hosted Windows test worker."""
import os
from pathlib import Path
import subprocess
import tempfile
from build_candidate import APP, build


def expected_rollback(active, previous, target, request):
    """Document the matrix used by the real installer tests; not a release verifier."""
    from build_candidate import version
    new = version(target)
    if not active:
        return not previous and not request
    old = version(active)
    if previous and version(previous) >= old:
        return False
    if new >= old:
        return not request
    return request == active and target == previous


def run():
    if os.name != 'nt' or os.getenv('GITHUB_ACTIONS') != 'true' or os.getenv('RUNNER_ENVIRONMENT') != 'github-hosted':
        raise RuntimeError('This smoke modifies a disposable Windows profile; no local or self-hosted run.')
    import winreg
    local = Path(os.environ['LOCALAPPDATA'])
    app, profile = local / 'Programs/ATCX', local / 'ATCX'
    state = r'Software\ATCX\Installer'
    product = r'Software\Microsoft\Windows\CurrentVersion\Uninstall\{C74C6E31-8E7A-4B85-9A71-202600000001}_is1'

    def value(key, field):
        try:
            access = winreg.KEY_READ | winreg.KEY_WOW64_64KEY
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, key, 0, access) as handle:
                return winreg.QueryValueEx(handle, field)[0]
        except FileNotFoundError:
            return None

    if app.exists() or profile.exists() or value(product, 'DisplayVersion') is not None or value(state, 'Active') is not None:
        raise RuntimeError('Cannot reuse an existing ATCX profile or installation')
    profile.mkdir()
    sentinel = profile / 'atcx-ci-preservation.txt'
    sentinel.write_bytes(b'CI only')

    def check(active, previous):
        if (value(product, 'DisplayVersion'), value(state, 'Active'), value(state, 'Previous')) != (active, active, previous):
            raise RuntimeError('Unexpected active or previous version')
        if active and not (app / 'versions' / active / APP).is_file():
            raise RuntimeError('Active version binary missing')
        if sentinel.read_bytes() != b'CI only':
            raise RuntimeError('Installer changed user profile')

    def setup(exe, allow=True, request=''):
        args = [str(exe), '/VERYSILENT', '/NORESTART', '/SUPPRESSMSGBOXES', '/SP-']
        if request:
            args.append('/ROLLBACKFROM=' + request)
        result = subprocess.run(args, timeout=180)
        if allow and result.returncode != 0:
            raise RuntimeError(f'Windows setup failed: {result.returncode}')
        if not allow and result.returncode != 7:
            raise RuntimeError(f'Expected a PrepareToInstall policy rejection, got {result.returncode}')

    with tempfile.TemporaryDirectory(prefix='atcx-matrix-') as folder:
        a, b = '0.1.0', '0.2.0'  # disposable test versions, never published
        first, second = [build(tag, Path(folder) / tag) for tag in (a, b)]
        setup(first)
        check(a, '')
        setup(second)
        check(b, a)
        binary = app / 'versions' / b / APP
        binary.unlink()  # Simulated missing binary, not an installed user copy.
        setup(second)
        check(b, a)
        setup(first, False)
        check(b, a)
        setup(first, False, '9.9.9')
        check(b, a)
        setup(first, True, b)
        check(a, '')
        setup(app / 'unins000.exe')
        check(None, None)
        if any((app / 'versions' / tag / APP).exists() for tag in (a, b)):
            raise RuntimeError('An installed program survived uninstall')
        print('PASS: fresh install, upgrade, repair, two blocked downgrades, rollback, uninstall and profile retention.')


if __name__ == '__main__':
    run()
