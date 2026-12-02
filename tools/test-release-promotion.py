"""Published-process promotion proof. Private fixture/keys are never release artifacts."""
from ci_text import configure_console
configure_console()
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import zipfile
import base64
import socket
import urllib.request
import time
from authority_fixture import checked_document, read_authority_catalog


PUBLIC_ERROR_CODES = frozenset({
    'authority-mount-mismatch', 'configuration-access-denied', 'configuration-invalid',
    'file-access-denied', 'integrity-failed', 'missing-store-root', 'signing-key-mismatch',
    'storage-failed', 'timeout',
})
PUBLIC_ERROR_TYPES = {
    'AuthorityRootException': 'authority-root-error',
    'DirectoryNotFoundException': 'input-not-found',
    'FileNotFoundException': 'input-not-found',
    'InvalidOperationException': 'invalid-operation',
    'JsonException': 'configuration-invalid',
}
LIST_FAILURE_PHASES = (
    ('AuthorityDisk.Rename(', 'authority-initialization-rename'),
    ('AuthorityStore.CheckInitializationMount(', 'authority-initialization-mount'),
    ('AuthorityDisk.FlushDirectory(', 'authority-initialization-flush'),
    ('AuthorityDisk.LockInitialization(', 'authority-initialization-gate'),
    ('AuthorityDisk.ReserveInitializationDirectory(', 'authority-initialization-reserve'),
    ('AuthorityDisk.Write(', 'authority-initialization-write'),
    ('AuthorityStore.IsPendingInitialization(', 'authority-initialization-validate-stage'),
    ('AuthorityStore.InitializationOwner(', 'authority-initialization-owner'),
    ('IntakeStore.PrepareStoreDirectories(', 'prepare-intake-directories'),
    ('DistributionMaintenanceLease.Acquire(', 'authority-maintenance-open'),
    ('AuthorityStore.OpenWriterFile(', 'authority-writer-open'),
    ('AuthorityStore.RequireOpenSnapshot(', 'authority-open-snapshot'),
    ('AuthorityStore.Initialize(', 'authority-initialization'),
    ('AuthorityStore.Open(', 'authority-open'),
    ('IntakeStore.List(', 'store-list'),
    ('IntakeStore..ctor(', 'store-open'),
)
PUBLIC_WINDOWS_ERRORS = frozenset({2, 3, 5, 32, 33, 50, 80, 87, 112, 120, 183, 267})
STARTUP_RETRY_LINE = re.compile(
    r'^AuthorityWindowsRetry operation=(initialization-rename|authority-open|authority-maintenance-open)'
    r' retries=([1-6]) wait_ms=(25|75|175|375|775|1575) first_error=(5|32) outcome=(completed|failed)$',
    re.MULTILINE,
)
INITIALIZATION_FAILURE_LINE = re.compile(
    r'^AuthorityInitializationFailure phase=(volume|gate|preflight-mounts|preflight-layout|reserve|writer|'
    r'reserved-layout|owner|documents|publish|complete-open) kind=(LegacyDatabase|ExistingDistribution|'
    r'UnrecognizedLayout|Damaged|UnsupportedFileSystem|MissingRoot|MountMismatch|none) '
    r'hresult=([0-9A-F]{8}) native=(-1|[0-9]{1,10})$', re.MULTILINE,
)


def command_error_category(result):
    # .NET host bundle statuses are reported as full 32-bit values on Windows.
    if os.name == 'nt' and result.returncode & 0xffffffff in (0x8000809f, 0x800080a0):
        return 'dotnet-bundle-extraction'
    if os.name != 'nt' and result.returncode < 0:
        return 'terminated-by-signal'
    match = re.search(r'^ERROR \[([a-z-]+)\](?: ([A-Za-z]+):)?', result.stderr, re.MULTILINE)
    if match:
        code, error_type = match.groups()
        if code in PUBLIC_ERROR_CODES:
            return code
        return PUBLIC_ERROR_TYPES.get(error_type, 'product-error')
    return 'unexpected-exit' if result.stdout or result.stderr else 'unexpected-exit-without-output'


def initial_list_failure_details(binary, store, stderr):
    details = {'layout': initial_list_layout(store)}
    initialization = INITIALIZATION_FAILURE_LINE.search(stderr)
    if initialization:
        phase, kind, hresult, native = initialization.groups()
        details.update(open_phase=phase, root_kind=kind, cause_hresult=hresult, cause_native=native)
    retries = STARTUP_RETRY_LINE.findall(stderr)
    if retries:
        operation, count, wait, error, outcome = retries[-1]
        details['sharing_retry'] = f'{operation}/{count}/{wait}/{error}/{outcome}'
    # The distribution CLI records the same support ID in its private crash report.
    match = re.search(r'지원 ID: ([a-f0-9]{32})$', stderr, re.MULTILINE)
    if not match:
        return details
    source = 'distribution-command:' + match[1]
    for path in (binary.parent / 'logs').glob('crash-*.json'):
        try:
            report = json.loads(path.read_text(encoding='utf-8'))
        except (OSError, ValueError):
            continue
        if isinstance(report, dict) and report.get('source') == source:
            trace = '\n'.join(report[field] for field in ('stackTrace', 'exception')
                              if isinstance(report.get(field), str))
            initializing = 'AuthorityStore.Initialize(' in trace
            for method, phase in LIST_FAILURE_PHASES:
                if method in trace and (not method.startswith('AuthorityDisk.') or initializing):
                    details['phase'] = phase
                    break
            if os.name == 'nt':
                native = report.get('nativeError')
                hresult = report.get('baseHResult')
                if type(native) is not int and type(hresult) is int and hresult & 0xffff0000 == 0x80070000:
                    native = hresult & 0xffff
                if type(native) is int and native in PUBLIC_WINDOWS_ERRORS:
                    details['win32'] = native
            break
    return details


def initial_list_layout(store):
    stage = store / '.authority-init.v1'
    try:
        if (store / 'authority' / 'HEAD').is_file():
            return 'published'
        if (stage / 'HEAD').is_file():
            return 'prepared'
        if any(stage.glob('.bootstrap-owner.tmp-*')):
            return 'staging-owned'
        if (store / '.writer.lock').is_file():
            return 'writer-created'
        return 'reserved' if stage.is_dir() else 'unreserved'
    except OSError:
        return 'unavailable'


def fail_command(stage, role, form, exit_code, category, details=None):
    # Each interpolated field is a harness label, a fixed category, or a process status.
    # SystemExit keeps the public error free of argv, exception messages and traceback paths.
    detail = ''.join(f' {field}={value}' for field, value in (details or {}).items())
    raise SystemExit(f'Promotion proof failed: stage={stage} exit_code={exit_code} '
                     f'execution_form={role}/{form}/{os.name} category={category}{detail}')


def write_command_log(path, result, secret=False):
    # Credential provisioning stdout is consumed in memory only, never retained in a command log.
    path.write_text('secret output omitted\n' if secret else result.stdout + result.stderr, encoding='utf-8')


def inventory(root):
    return {str(path.relative_to(root)): ('directory' if path.is_dir() else hashlib.sha256(path.read_bytes()).hexdigest())
            for path in root.rglob('*')}


def verify_promotion_authority(root, jobs, inspection):
    authority = root / 'authority'
    head, catalog_reference, catalog = read_authority_catalog(root)
    generation = head['generation']
    catalog_generation = int(Path(catalog_reference).stem)
    releases = [(row['id'], row['job']) for row in catalog['releases']]
    history = inspection['history']
    if (catalog['schemaVersion'] != 1 or catalog['promotionReady'] is not True or
            releases != list(jobs.items()) or catalog['promotions'] != history or
            inspection['revision'] != history[-1]['revision'] or
            inspection['recommendedRelease'] != history[-1]['releaseId']):
        raise ValueError('Catalog history or publications differ from the CLI result')

    observed = []
    for number in range(generation + 1):
        raw = (authority / f'events/{number:06}.json').read_bytes()
        if number == generation and hashlib.sha256(raw).hexdigest() != head['sha256']['events']:
            raise ValueError('Audit digest differs from HEAD')
        batch = checked_document(raw, 'batchSha256')
        if batch['schemaVersion'] != 1 or batch['generation'] != number:
            raise ValueError('Invalid audit batch generation')
        for ordinal, record in enumerate(batch['events']):
            if record['generation'] != number or record['ordinal'] != ordinal:
                raise ValueError('Invalid authority audit record position')
            action = record['action']
            if action in ('published', 'release-promoted'):
                observed.append((number, action, record['job']))
    if ([job for _, action, job in observed if action == 'published'] != list(jobs.values()) or
            [release for _, action, release in observed if action == 'release-promoted'] !=
            [event['releaseId'] for event in history] or observed[-1][0] != catalog_generation):
        raise ValueError('Authority audit differs from the CLI publication or promotion history')
    return catalog_reference, observed


def main():
    p=argparse.ArgumentParser(); p.add_argument('--root',required=True); p.add_argument('--server',required=True); p.add_argument('--launcher',required=True); p.add_argument('--catalog-proof',action='store_true')
    p.add_argument('--require-file-authority',action='store_true',help='Compatibility flag. Every run verifies file authority.')
    p.add_argument('--server-form', choices=('single-file', 'multi-file'), default='unspecified')
    p.add_argument('--launcher-form', choices=('single-file', 'multi-file'), default='unspecified')
    args=p.parse_args(); root=Path(args.root).resolve(); server=Path(args.server).resolve(); launcher=Path(args.launcher).resolve()
    if root.exists(): raise ValueError('Use a new private test root')
    root.mkdir(parents=True); counter=0
    def run(stage, role, *values, expected=0):
        nonlocal counter
        counter += 1
        binary, form = (server, args.server_form) if role == 'server' else (launcher, args.launcher_form)
        env = {**os.environ, 'UE_DT_PROMOTION_OPEN_DIAGNOSTICS': '1'} if stage == 'initial-store-list' else None
        try:
            result = subprocess.run([str(binary), *map(str, values)], capture_output=True,
                                    text=True, encoding='utf-8', errors='replace', timeout=60, env=env)
        except subprocess.TimeoutExpired:
            fail_command(stage, role, form, 'unavailable', 'process-timeout')
        except OSError:
            fail_command(stage, role, form, 'unavailable', 'process-start-failed')
        write_command_log(root / f'command-{counter:02d}.log', result, secret=values[:1] == ('token-issue',))
        if result.returncode != expected and not (expected == 1 and result.returncode != 0):
            category = command_error_category(result) if result.returncode else 'unexpected-success'
            details = initial_list_failure_details(binary, root / 'server', result.stderr) if stage == 'initial-store-list' else None
            fail_command(stage, role, form, result.returncode, category, details)
        return result.stdout
    def write(path,value): path.write_text(json.dumps(value), encoding='utf-8')
    run('generate-signing-key','launcher','generate-signing-key','--private-key',root/'sign.pem','--public-key',root/'public.pem')
    with socket.socket() as reservation: reservation.bind(('127.0.0.1',0)); port=reservation.getsockname()[1]
    (root/'server').mkdir()
    write(root/'server.json',{'root':str(root/'server'),'publicUrl':'https://localhost:19443','listenUrl':'http://127.0.0.1:'+str(port),
        'signingKeyPath':str(root/'sign.pem'),'policyPath':str(root/'policy.json')})
    config=['--config',root/'server.json']
    assert json.loads(run('initial-store-list','server','list',*config)) == []
    track=['--project-id','demo','--environment','prod','--channel','stable','--platform','windows-x64']
    source=root/'server'
    jobs={}
    def publish(version):
        upload=root/'server'/'incoming'/f'upload-{version}'; upload.mkdir(parents=True); archive=upload/'Windows.zip'
        with zipfile.ZipFile(archive,'x') as z: z.writestr('game.exe',b'non-executed promotion test payload')
        run(f'metadata-{version}','launcher','release-metadata','--zip',archive,*track,'--version',version,'--entry-point','game.exe','--output',upload/'release.json')
        job=json.loads(run(f'ingest-{version}','server','ingest',upload,*config))
        run(f'approve-{version}','server','approve',job['id'],*config)
        jobs[f'demo/prod/stable/{version}/windows-x64']=job['id']
    publish('2.0.0')
    initial=json.loads(run('inspect-before-promotion','server','promotion','inspect',*track,*config)); assert initial['revision']==0 and initial['recommendedRelease'] is None
    promoted=json.loads(run('promote-initial','server','promote',*track,'--version','2.0.0','--expected-revision','0','--reason','isolated validation',*config))
    publish('9.0.0'); publish('1.0.0')
    after=json.loads(run('inspect-after-approvals','server','promotion','inspect',*track,*config)); assert after['recommendedRelease']==promoted['recommendedRelease'] and after['revision']==promoted['revision']
    before_retries=verify_promotion_authority(source,jobs,after)
    same=json.loads(run('promote-same-target','server','promote',*track,'--version','2.0.0','--expected-revision',after['revision'],'--reason','repeat',*config)); assert same['revision']==after['revision']
    run('reject-stale-revision','server','promote',*track,'--version','1.0.0','--expected-revision','0','--reason','stale',*config,expected=1)
    if verify_promotion_authority(source,jobs,same) != before_retries:
        raise ValueError('No-op or stale request changed the authority catalog or audit')
    final_inspection=same
    summary={'publishedProcesses':True,'approvalDoesNotPromote':True,'higherAndOlderApprovalPreserveRecommendation':True,
        'sameTargetNoOp':True,'staleRevisionRejected':True,'fileAuthorityVerified':False,'companyValidation':False}
    if args.catalog_proof:
        write(root/'policy.json',{'clients':[{'id':'all','addresses':['127.0.0.1/32'],'grants':[{'projectId':'demo','environment':'prod','channel':'stable'}]},
            {'id':'old','addresses':['127.0.0.1/32'],'grants':[{'projectId':'demo','environment':'prod','channel':'stable','versions':['2.0.0']}]}]})
        all_token=run('issue-full-grant-token','server','token-issue','all',*config).strip()
        old_token=run('issue-limited-grant-token','server','token-issue','old',*config).strip()
        with (root/'server.log').open('w', encoding='utf-8') as log:
            try:
                process=subprocess.Popen([str(server),'serve',*map(str,config)],stdout=log,stderr=log)
            except OSError:
                fail_command('serve-start','server',args.server_form,'unavailable','process-start-failed')
            try:
                def catalog(token,new=True):
                    req=urllib.request.Request('http://127.0.0.1:'+str(port)+'/api/v1/catalog'+('?selectionPolicy=explicit-promotion-v1' if new else ''),headers={'Authorization':'Bearer '+token})
                    with urllib.request.urlopen(req,timeout=10) as response: envelope=json.load(response)
                    return json.loads(base64.b64decode(envelope['payload']))
                for attempt in range(100):
                    try: a=catalog(all_token); break
                    except (OSError,urllib.error.URLError):
                        if process.poll() is not None:
                            result = subprocess.CompletedProcess(
                                [], process.returncode, '',
                                (root/'server.log').read_text(encoding='utf-8', errors='replace'))
                            fail_command('serve-readiness','server',args.server_form,result.returncode,
                                         command_error_category(result) if result.returncode else 'unexpected-success')
                        time.sleep(.1)
                else: fail_command('serve-readiness','server',args.server_form,'unavailable','readiness-timeout')
                releases=a['projects'][0]['releases']; assert len(releases)==3 and [r['version'] for r in releases if r['isLatest']]==['2.0.0']
                legacy=catalog(all_token,False); assert [r['version'] for r in legacy['projects'][0]['releases']]==['2.0.0']
                final_inspection=json.loads(run('promote-previous-version','server','promote',*track,'--version','1.0.0','--expected-revision',after['revision'],'--reason','explicit previous version',*config))
                a=catalog(all_token); limited=catalog(old_token)
                assert [r['version'] for r in a['projects'][0]['releases'] if r['isLatest']]==['1.0.0']
                assert [r['version'] for r in limited['projects'][0]['releases'] if r['isLatest']]==['2.0.0']
                assert a['sequence']>legacy['sequence']; summary['catalogAndPerPcPromotionProof']=True
            finally:
                process.terminate(); process.wait(timeout=15)
    def migration(target, expected):
        path=root/(target.name+'-migration.json')
        write(path,{'root':str(target)})
        before=inventory(target)
        for step, mode in (('dry-run','--dry-run'), ('apply','--apply'), ('repeat-apply','--apply')):
            result=run(f'migrate-{target.name}-{step}','server','promotion','migrate',mode,'--config',path,expected=expected)
            if expected==0:
                assert json.loads(result)=={'ready':True,'applyRequired':False,'baselineReleases':[]}
            assert before==inventory(target)

    legacy=root/'legacy'; legacy.mkdir()
    (legacy/'distribution.db').write_bytes(b'legacy marker')
    migration(legacy,1)
    summary['legacyRejectedUnchanged']=True
    verify_promotion_authority(source,jobs,final_inspection)
    migration(source,0)
    mixed=root/'mixed'; shutil.copytree(source,mixed)
    (mixed/'distribution.db').write_bytes(b'legacy marker')
    migration(mixed,1)
    damaged=root/'damaged'; shutil.copytree(source,damaged)
    (damaged/'authority'/'HEAD').write_text('{}',encoding='utf-8')
    migration(damaged,1)
    summary['fileAuthorityVerified']=True
    write(root/'summary.json',summary); print('PASS: '+str(root))


if __name__=='__main__':main()
