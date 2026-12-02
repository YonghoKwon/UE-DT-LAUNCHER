"""Prepare a private operator plan only. Never install, restart or provision here."""
import argparse
import json
from pathlib import Path
import shlex
from fixture_contract import claim, unlinked, digest
from evidence_contract import atomic


def plan(platform, package, next_package=None):
    quote = (lambda value: "'" + str(value).replace("'", "''") + "'") if platform == 'windows' else shlex.quote
    current = next_package or package
    if platform == 'windows':
        steps = [
            ('preflight', 'read-only', '\n'.join(
                f'Get-AuthenticodeSignature -LiteralPath {quote(path)} | Format-List Status,SignerCertificate,TimeStamperCertificate'
                for path in (package, next_package) if path), 'Both inputs must match approved hashes, signer and trusted timestamp. Save the VM boot time and snapshot.'),
            ('install', 'guest-apply', f'msiexec /i {quote(package)} /qn /norestart /L*v install-private.log', 'Exit 0 or 3010; no unapproved reboot; correct files/service installed'),
            ('service', 'read-only', 'Get-Service UeDtLauncherAgent; sc.exe qc UeDtLauncherAgent', 'Automatic start and LocalService; protected credentials are not shared with GUI'),
            ('connect', 'read-only', 'UeDtLauncher.exe agent status; UeDtLauncher.exe doctor --config "<PROTECTED_CONFIG>" --online --format text', 'Exact allowed target; online auth, signatures, IPC and actual service identity'),
            ('upgrade', 'guest-apply' if next_package else 'waiting-artifact', f'msiexec /i {quote(next_package or "<NEXT_SIGNED_MSI>")} /qn /norestart /L*v upgrade-private.log', 'Next version; config/app/state/data/backup preserved'),
            ('repair', 'guest-apply', f'msiexec /fomus {quote(current)} /qn /norestart /L*v repair-private.log', 'Installer files restored; protected content/credentials unchanged'),
            ('recovery', 'manual-confirmation', 'Restore the approved pre-upgrade snapshot in a separate rehearsal, then repeat service and connect checks.', 'Previous version and backup inventory recover. Re-enter the main sequence on the verified next version.'),
            ('reboot', 'manual-confirmation', 'Reboot the approved guest through its console.', 'Boot time changes. Check again before manually starting the service.'),
            ('after-reboot', 'read-only', '(Get-CimInstance Win32_OperatingSystem).LastBootUpTime; Get-Service UeDtLauncherAgent; sc.exe qc UeDtLauncherAgent',
             'Automatic service runs under LocalService. Repeat connect and compare the protected inventory.'),
            ('uninstall', 'guest-apply', f'msiexec /x {quote(current)} /qn /norestart /L*v uninstall-private.log', 'Exit 0 or 3010. If required, perform an approved reboot.'),
            ('after-uninstall', 'read-only', 'Get-Service UeDtLauncherAgent -ErrorAction SilentlyContinue; Get-ChildItem -LiteralPath "$env:ProgramFiles\\UE-DT Launcher" -Filter *.exe -ErrorAction SilentlyContinue',
             'No installed service or product executables. Verify config, content, state and backup preservation.')]
    else:
        steps = [
            ('preflight', 'read-only', 'cat /etc/os-release; cat /proc/sys/kernel/random/boot_id\n' + '\n'.join(
                f'rpm --checksig --verbose {quote(path)}' for path in (package, next_package) if path),
             'Approved RHEL 8 guest. Both inputs must match approved hashes and signer. Record the boot ID and snapshot.'),
            ('install', 'guest-apply', f'sudo rpm -Uvh {quote(package)}', 'Exact package; credentials root:uedt0750, config root:uedt0640'),
            ('service', 'guest-apply', 'sudo systemctl enable --now ue-dt-launcher-agent.service; systemctl status ue-dt-launcher-agent.service', 'Actual uedt identity, automatic start, no unapproved policy bypass'),
            ('connect', 'read-only', '/opt/ue-dt-launcher/UeDtLauncher agent status; /opt/ue-dt-launcher/UeDtLauncher doctor --config /etc/ue-dt-launcher/launcher.config.json --online --format text', 'IPC/online verification; actual account credential access and unrelated-account denial'),
            ('upgrade', 'guest-apply' if next_package else 'waiting-artifact', f'sudo rpm -Uvh {quote(next_package or "<NEXT_SIGNED_RPM>")}', 'Version updated; config(noreplace), app/state/data/backup preserved'),
            ('repair', 'guest-apply', f'sudo rpm --replacepkgs -Uvh {quote(current)}', 'Exact package reinstalled; config/content/state/data/backup preserved'),
            ('verify', 'read-only', 'rpm -V ue-dt-launcher; getenforce; sudo ausearch -m AVC -ts recent', 'SELinux/ownership evidence; do not disable enforcing to make tests pass'),
            ('recovery', 'manual-confirmation', 'Restore the approved pre-upgrade snapshot in a separate rehearsal, then repeat service and connect checks.', 'Previous version and backup inventory recover. Re-enter the main sequence on the verified next version.'),
            ('reboot', 'manual-confirmation', 'Reboot the approved guest through its console.', 'Boot ID changes. Check again before manually starting the service.'),
            ('after-reboot', 'read-only', 'cat /proc/sys/kernel/random/boot_id; systemctl is-enabled ue-dt-launcher-agent.service; systemctl is-active ue-dt-launcher-agent.service; systemctl show -p User ue-dt-launcher-agent.service',
             'Enabled and active under uedt. Repeat connect and compare the protected inventory.'),
            ('uninstall', 'guest-apply', 'sudo rpm -e ue-dt-launcher', 'Exit 0. Record any config moved to .rpmsave.'),
            ('after-uninstall', 'read-only', 'rpm -q ue-dt-launcher; systemctl show -p LoadState ue-dt-launcher-agent.service',
             'RPM absent and service LoadState=not-found. Verify config or .rpmsave, content, state and backup preservation.')]
    return [{'name': name, 'kind': kind, 'command': command, 'expected': expected, 'status': 'not-run'}
            for name, kind, command, expected in steps]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--platform', choices=['windows', 'rhel8'], required=True)
    parser.add_argument('--package', type=Path, required=True)
    parser.add_argument('--next-package', type=Path)
    parser.add_argument('--output', type=Path, required=True, help='New private plan directory')
    args = parser.parse_args()
    packages = [unlinked(path).resolve(strict=True) for path in (args.package, args.next_package) if path]
    suffix = '.msi' if args.platform == 'windows' else '.rpm'
    if any(not path.is_file() or path.suffix.lower() != suffix for path in packages):
        raise ValueError('Expected exact package files for the selected platform')
    root = claim(args.output)
    rows = plan(args.platform, str(packages[0]), str(packages[1]) if len(packages) > 1 else None)
    result = {'schemaVersion': 1, 'platform': args.platform, 'execution': 'operator-plan-only',
        'requirements': ['Disposable approved guest; never current development host',
            'Guest snapshot and separate backup before applying installer actions',
            'Administrator-approved signer/credential/proxy/data policies; no guessed production values',
            'Explicit authorization for each install/upgrade/repair/uninstall/reboot',
            'Hash/ACL inventory before and after; runtime observations separate from payload/data'],
        'packages': [{'name': path.name, 'sha256': digest(path)} for path in packages], 'checks': rows}
    atomic(root/'plan.json', result)
    lines = ['# Company acceptance operator plan', '', 'All checks are **not run**.', '',
             *['- ' + value for value in result['requirements']], '', '## Package SHA-256', '']
    lines += [f"- {item['sha256']}  {item['name']}" for item in result['packages']]
    for row in rows:
        lines += ['', '## ' + row['name'], '', f"Action type: {row['kind']}.", '']
        if row['kind'] in ('read-only', 'guest-apply'):
            lines += ['~~~' + ('powershell' if args.platform == 'windows' else 'bash'), row['command'], '~~~']
        else:
            lines.append(row['command'])
        lines += ['', row['expected']]
    (root/'plan.md').write_text('\n'.join(lines)+'\n', encoding='utf-8')
    print('PASS: private operator plan prepared; no installation, service, account or reboot performed')


if __name__ == '__main__':
    main()
