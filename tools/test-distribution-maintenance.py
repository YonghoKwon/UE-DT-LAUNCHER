"""Offline backup/controlled restore of an OWNED synthetic fixture, never company data."""
from ci_text import configure_console
configure_console()
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
from fixture_contract import claim, inside, verify


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--server',required=True,type=Path)
    parser.add_argument('--config',required=True,type=Path,help='Stopped synthetic server.json')
    parser.add_argument('--output',required=True,type=Path,help='New proof directory')
    parser.add_argument('--launcher',type=Path,help='Matching published launcher for authenticated restored install proof')
    args=parser.parse_args()
    executable=str(args.server.resolve()); config=args.config.resolve()
    settings=verify(config.parent,config,executable)
    from gui_fixture_evidence import validate_origin, wait_server_ready
    validate_origin(settings['publicUrl']);validate_origin(settings['listenUrl'])
    claim(args.output)
    flags=subprocess.CREATE_NO_WINDOW if os.name=='nt' else 0
    counter=0
    def phase(name):
        (args.output/'headless-phase').write_text(name,encoding='ascii')

    def run(*command,expected=0):
        nonlocal counter
        counter+=1
        result=subprocess.run([executable,*map(str,command),'--config',str(config)],capture_output=True,text=True,encoding='utf-8',timeout=120,creationflags=flags)
        (args.output/('private-command-'+str(counter)+'.log')).write_text('secret output omitted\n' if command[:1]==('token-issue',) else result.stdout+result.stderr,encoding='utf-8')
        if (expected is None and result.returncode==0) or (expected is not None and result.returncode!=expected):raise RuntimeError('Maintenance command failed: '+str(command[:2]))
        return result.stdout
    backup=args.output/'backup'; target=args.output/'restored'
    phase('backup')
    run('backup','plan'); run('backup','create','--output',backup); run('backup','verify','--backup',backup)
    phase('restore-stage')
    run('restore','stage','--backup',backup,'--target',target)
    target_settings={**settings,'root':str(target)}
    target_config=args.output/'target-server.json';target_config.write_text(json.dumps(target_settings),encoding='utf-8')
    phase('staged-serve-fence')
    denied=subprocess.run([executable,'serve','--config',str(target_config)],capture_output=True,timeout=15,creationflags=flags)
    if denied.returncode==0:raise RuntimeError('Staged target was served')
    private_key=Path(settings['signingKeyPath']).read_bytes()
    for file in (backup/'content').rglob('*'):
        if file.is_file() and file.stat().st_size==len(private_key) and file.read_bytes()==private_key:raise RuntimeError('Private signing key entered backup')
    phase('revoke-source-credential')
    previous_ids={row['id'] for row in json.loads(run('token-list'))}
    run('token-issue','pc-test')
    issued=[row for row in json.loads(run('token-list')) if row['id'] not in previous_ids]
    if len(issued)!=1 or issued[0]['client']!='pc-test' or issued[0]['revoked']:
        raise RuntimeError('Expected one newly issued fixture credential')
    revoked_id=issued[0]['id']
    run('token-revoke-id','--id',revoked_id)
    phase('live-backup-fence')
    with (args.output/'server-private.log').open('w', encoding='utf-8') as log:
        owned=subprocess.Popen([executable,'serve','--config',str(config)],stdout=log,stderr=log,creationflags=flags)
        try:
            wait_server_ready(owned, settings['listenUrl'], timeout=15)
            failure=subprocess.run([executable,'backup','create','--output',str(args.output/'must-not-exist'),'--config',str(config)],capture_output=True,timeout=30,creationflags=flags)
            if failure.returncode==0 or (args.output/'must-not-exist').exists():raise RuntimeError('Live server did not exclude backup')
        finally:
            owned.terminate();owned.wait(timeout=15)
    phase('restore-activate')
    run('restore','activate','--target',target,'--confirm')
    target_settings['policyPath']=str(target/'restored-policy.json');target_config.write_text(json.dumps(target_settings),encoding='utf-8')
    restored_authenticated=False
    if args.launcher:
        phase('register-restored-client')
        launcher=str(args.launcher.resolve());registration=args.output/'restored-device-public.json';key_id='restore-probe-'+__import__('uuid').uuid4().hex[:8]
        environment={**os.environ,'UE_DT_AGENT_DATA_ROOT':str(args.output/'probe-private')}
        def client(*arguments):
            result=subprocess.run([launcher,*map(str,arguments)],env=environment,capture_output=True,timeout=120,creationflags=flags)
            if result.returncode:raise RuntimeError('Restored client proof failed')
        client('credential','keygen','--name','restore-probe','--key-id',key_id,'--storage','portable','--public-out',registration)
        result=subprocess.run([executable,'client-key','add','--client','pc-test','--public-key',str(registration),'--config',str(target_config)],capture_output=True,timeout=30,creationflags=flags)
        if result.returncode:raise RuntimeError('Restored device registration failed')
        client_config=args.output/'restored-client.json'
        config_value={'schemaVersion':3,'deploymentMode':'portable','distributionServerUrl':settings['publicUrl'],'projectId':'demo','clientProfile':'developer','environment':'prod','channel':'stable','versionPolicy':'exact','requestedVersion':'2.0.0','targetPlatform':'windows-x64' if os.name=='nt' else 'linux-x64','installDir':str(args.output/'probe-apps'),'stateRootDir':str(args.output/'probe-state'),'logDir':str(args.output/'probe-logs'),'requireSignedManifests':True,'launchAfterUpdate':False,'security':{'authenticationMode':'request-signature-v1','requireHttps':False,'credentialName':'restore-probe','allowedDownloadHosts':['127.0.0.1'],'trustedSigningKeys':[{'keyId':settings.get('signingKeyId','release-1'),'publicKeyPath':str(config.parent/'public.pem')}]}}
        client_config.write_text(json.dumps(config_value),encoding='utf-8')
        phase('restored-install')
        with (args.output/'restored-server-private.log').open('w', encoding='utf-8') as log:
            restored=subprocess.Popen([executable,'serve','--config',str(target_config)],stdout=log,stderr=log,creationflags=flags)
            try:
                wait_server_ready(restored, settings['listenUrl'], timeout=15)
                client('run','--config',client_config,'--no-launch');restored_authenticated=True
            finally:restored.terminate();restored.wait(timeout=15)
    phase('temporary-retention')
    import uuid
    temporary_name='processing/headless-cleanup-'+uuid.uuid4().hex[:8]
    temporary=Path(settings['root'])/temporary_name;temporary.mkdir(exist_ok=False)
    (temporary/'data.bin').write_bytes(b'owned-temporary')
    plan=args.output/'retention-plan.json'
    run('retention','plan','--temporary',temporary_name,'--output',plan)
    (temporary/'data.bin').write_bytes(b'changed-plan')
    run('retention','apply','--plan',plan,'--confirm',expected=None)
    if not temporary.exists():raise RuntimeError('Stale plan deleted content')
    run('retention','plan','--temporary',temporary_name,'--output',plan)
    run('retention','apply','--plan',plan,'--confirm')
    if temporary.exists():raise RuntimeError('Confirmed cleanup failed')
    phase('verify-restored-token-list')
    inspection=subprocess.run([executable,'token-list','--config',str(target_config),'--error-details'],
                              capture_output=True,timeout=30,creationflags=flags)
    (args.output/'private-restore-inspection.log').write_bytes(inspection.stderr)
    phase('verify-restored-token-command')
    inspection.check_returncode()
    phase('verify-restored-token-json')
    rows=json.loads(inspection.stdout)
    phase('verify-restored-token-missing')
    restored_token=next((row for row in rows if row['id']==revoked_id),None)
    if restored_token is None:
        raise RuntimeError('Restored authority omitted the fixture credential')
    phase('verify-restored-token-revocation')
    if not restored_token['revoked']:
        raise RuntimeError('Restore resurrected credential')
    for name,authority_root in (('source',Path(settings['root'])),('restored',target),('backup',backup/'content')):
        phase(f'verify-{name}-head')
        if not (authority_root/'authority'/'HEAD').is_file():
            raise RuntimeError('Maintenance authority HEAD was missing')
        phase(f'verify-{name}-storage-format')
        if name == 'source' and os.environ.get('UE_DT_STORAGE_FORMAT_PROBE') == 'inject-json-temp':
            projection = authority_root / 'upload-status'
            projection.mkdir(exist_ok=True)
            (projection / ('.1.0.0.json.db' + '0' * 30 + '.tmp')).touch(exist_ok=False)
        try:
            match = next(authority_root.rglob('*.db*'), None)
        except OSError as error:
            print(f'StorageFormatProbe outcome=enumeration-error errno={error.errno or 0} winerror={getattr(error, "winerror", 0) or 0}', flush=True)
            raise
        if match is not None:
            kind = 'atomic-json-temp' if re.fullmatch(r'\..+\.json\.db[0-9a-f]{30}\.tmp', match.name, re.I) else 'other'
            parent = match.parent.relative_to(authority_root).parts
            scope = 'root' if not parent else parent[0] if parent[0] in ('authority', 'processing', 'archive', 'incoming', 'releases', 'upload-status') else 'other'
            print(f'StorageFormatProbe outcome=match kind={kind} scope={scope}', flush=True)
            raise RuntimeError('Maintenance used an unexpected storage format')
    summary={'schemaVersion':1,'backup_verified':True,'live_exclusion':True,'staged_fence':True,'latest_revocation_preserved':True,
             'private_key_included':False,'source_loss_recovery_tested':False,'stale_retention_plan_rejected':True,'confirmed_temp_cleanup':True,'restored_authenticated_install':restored_authenticated}
    (args.output/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
    print('PASS: published offline backup and controlled restore')


if __name__=='__main__':main()
