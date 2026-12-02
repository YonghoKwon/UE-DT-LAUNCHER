"""Functional CI runner. Private synthetic roots/logs never become artifacts."""
from ci_text import configure_console
configure_console()
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from evidence_contract import Evidence
from fixture_contract import claim


AUTH_PHASES = frozenset((
    'provisioning', 'installation-and-repair', 'service-selection', 'agent-setup',
    'service-selection-prepare', 'service-selection-start-previous', 'service-selection-reject-change',
    'service-selection-stop-previous', 'service-selection-recover', 'service-selection-start-selected',
    'operation-cancellation', 'credential-lifecycle', 'scheduled-check', 'revocation',
    'fixture-shutdown',
))
MAINTENANCE_PHASES = frozenset((
    'backup', 'restore-stage', 'staged-serve-fence', 'revoke-source-credential',
    'live-backup-fence', 'restore-activate', 'register-restored-client',
    'restored-install', 'temporary-retention',
    'verify-restored-token-list', 'verify-restored-token-command', 'verify-restored-token-json',
    'verify-restored-token-missing', 'verify-restored-token-revocation',
    'verify-source-head', 'verify-source-storage-format',
    'verify-restored-head', 'verify-restored-storage-format',
    'verify-backup-head', 'verify-backup-storage-format',
))


def read_phase(fixture, allowed):
    try:
        with (fixture/'headless-phase').open(encoding='ascii') as marker:
            phase = marker.read(64)
    except (OSError, UnicodeError):
        return 'unavailable'
    return phase if phase in allowed else 'unavailable'


def main():
    parser=argparse.ArgumentParser()
    for name in ('launcher','agent','server','output'):parser.add_argument('--'+name,required=True)
    args=parser.parse_args();tools=Path(__file__).resolve().parent
    private=Path(tempfile.mkdtemp(prefix='uedt-headless-'));fixture=private/'fixture'
    if os.name == 'nt' and os.environ.get('UE_DT_STORAGE_FORMAT_PROBE') in ('1', 'inject-json-temp'):
        import ctypes
        def format_category(path):
            volume = ctypes.create_unicode_buffer(32768)
            format_name = ctypes.create_unicode_buffer(32)
            kernel = ctypes.windll.kernel32
            if kernel.GetVolumePathNameW(str(path), volume, len(volume)) and kernel.GetVolumeInformationW(volume, None, 0, None, None, None, format_name, len(format_name)):
                if format_name.value in ('NTFS', 'ReFS'):
                    return format_name.value
                return 'other'
            return 'unavailable'
        print(f'StorageVolumeProbe fixture={format_category(private)} workspace={format_category(Path.cwd())}', flush=True)
    claim(private)
    binaries={name:str(Path(getattr(args,name)).resolve()) for name in ('launcher','agent','server')}
    evidence_report=Evidence(args.output,binaries,['auth-operations-schedule','offline-maintenance','catalog-restart'])
    try:
        def run(name,command,required_evidence=(),phase_source=None):
            evidence_report.start(name)
            code = None
            try:
                with (private/(name+'.log')).open('w',encoding='utf-8') as log:
                    result=subprocess.run(command,stdout=log,stderr=log,timeout=480,creationflags=subprocess.CREATE_NO_WINDOW if os.name=='nt' else 0)
                code = result.returncode
                failure = 'process-failed' if code else None
                if not failure and required_evidence:
                    evidence=json.loads((fixture/'summary.json').read_text(encoding='utf-8'))
                    if not isinstance(evidence,dict) or not all(evidence.get(key) is True for key in required_evidence):
                        failure = 'invalid-evidence'
            except subprocess.TimeoutExpired:
                failure = 'timeout'
            except (OSError, ValueError):
                failure = 'invalid-evidence' if code == 0 else 'process-failed'
            evidence_report.finish(name,failure is None,code,failure)
            if failure:
                if name == 'offline-maintenance' and os.environ.get('UE_DT_STORAGE_FORMAT_PROBE') in ('1', 'inject-json-temp'):
                    for line in (private/(name+'.log')).read_text(encoding='utf-8', errors='replace').splitlines():
                        if re.fullmatch(r'StorageFormatProbe outcome=(?:match kind=(?:atomic-json-temp|other) scope=(?:root|authority|processing|archive|incoming|releases|upload-status|other)|enumeration-error errno=[0-9]+ winerror=[0-9]+)', line):
                            print(line, flush=True)
                phase = f' phase={read_phase(*phase_source)}' if phase_source else ''
                print(f'Headless check failed: check={name}{phase} reason={failure} exitCode={code}', flush=True)
                raise RuntimeError('Functional proof failed')
        run('auth-operations-schedule',[sys.executable,str(tools/'test-intranet-auth.py'),'--root',str(fixture),
            *[part for name,path in binaries.items() for part in ('--'+name,path)],'--operation-proof','--credential-proof','--schedule-proof','--service-proof'],
            phase_source=(fixture, AUTH_PHASES),
            required_evidence=('owned_operation_cancellation','credential_lifecycle','read_only_scheduled_check',
                               'explicit_service_selection_proof','revoked_key_rejected'))
        maintenance=private/'maintenance'
        run('offline-maintenance',[sys.executable,str(tools/'test-distribution-maintenance.py'),'--server',binaries['server'],
            '--config',str(fixture/'server.json'),'--output',str(maintenance),'--launcher',binaries['launcher']],
            phase_source=(maintenance, MAINTENANCE_PHASES))
        run('catalog-restart',[sys.executable,str(tools/'test-catalog-sequence-restart.py'),'--server',binaries['server'],
            '--config',str(fixture/'server.json'),'--output',str(private/'sequence-restart'),'--client-id','pc-test'])
        success=True
    except (OSError,ValueError,subprocess.TimeoutExpired,RuntimeError):
        success=False
    evidence_report.complete(success)
    print(('PASS' if success else 'FAIL')+': headless operations; allowlisted summary only')
    return 0 if success else 1


if __name__=='__main__':sys.exit(main())
