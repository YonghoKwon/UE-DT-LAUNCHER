"""Synthetic published portable service: health failure and crash barriers. No OS service install."""
from ci_text import configure_console
configure_console()
import argparse
import hashlib
import http.server
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading
import time
from service_fixture_support import PAYLOAD, PAYLOAD_NAME, PAYLOAD_ARGUMENTS, SERVICE_ENTRY, Payload, use_fixture_python
from signed_legacy_fixture import configure

p=argparse.ArgumentParser(); p.add_argument('--launcher',required=True); args=p.parse_args()
launcher=str(Path(args.launcher).resolve()); root=Path(tempfile.mkdtemp(prefix='uedt-service-proof-'))
platform='windows-x64' if os.name=='nt' else 'linux-x64'
entry='game.exe' if os.name=='nt' else 'game.sh'
web=root/'web'; web.mkdir()
if os.name=='nt':
    shutil.copy2(Path(os.environ['SystemRoot'])/'System32'/'cmd.exe',web/entry)
else:
    (web/entry).write_text('#!/bin/sh\n'+SERVICE_ENTRY+'exit 1\n', encoding='utf-8')
shutil.copy2(PAYLOAD, web/PAYLOAD_NAME)
health_mode='fail'; health_entered=threading.Event(); release_health=threading.Event()
class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self,*a,**kw): super().__init__(*a,directory=str(web),**kw)
    def log_message(self,*a): pass
    def do_GET(self):
        if self.path=='/health':
            health_entered.set()
            if health_mode=='hold': release_health.wait(15)
            if health_mode=='timeout': time.sleep(3)
            if health_mode=='disconnect': self.close_connection=True; return
            try: self.send_response(200 if health_mode=='ok' else 500); self.end_headers()
            except (BrokenPipeError,ConnectionResetError): pass
        else: super().do_GET()
server=http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler)
threading.Thread(target=server.serve_forever,daemon=True).start()
url='http://127.0.0.1:'+str(server.server_port)
files=[dict(path=name,url=name,size=(web/name).stat().st_size,sha256=hashlib.sha256((web/name).read_bytes()).hexdigest(),
            executable=name==entry) for name in (entry,PAYLOAD_NAME)]
manifest=dict(appId='demo',version='1',platform=platform,entryPoint=entry,baseUrl=url+'/',files=files)
(web/'manifest.json').write_text(json.dumps(manifest), encoding='utf-8')
config=root/'config.json'
config.write_text(json.dumps(dict(schemaVersion=1,projectId='demo',targetPlatform=platform,manifestUrl=url+'/manifest.json',installDir=str(root/'app'),stateRootDir=str(root/'state'),logDir=str(root/'logs'),launchArguments=PAYLOAD_ARGUMENTS,serviceMode=dict(autoRestartApp=True,startupGraceSeconds=0,healthCheckUrl=url+'/health',healthCheckTimeoutSeconds=2))), encoding='utf-8')
options=json.loads(config.read_text(encoding='utf-8'));environment=dict(os.environ,UE_DT_AGENT_DATA_ROOT=str(root/'credentials'))
use_fixture_python(environment)
tls_server,manifest=configure(root,launcher,web,manifest,environment,options,'service')
config.write_text(json.dumps(options), encoding='utf-8')
snapshot=root/'state'/'service'/'demo'/'prod'/'stable'/platform/'service-state.json'
runtime=root/'state'/'demo'/platform/'runtime-state.json'
payload=Payload(root/'app')

def run(*command, expected, phase):
    log=root/('command-'+str(time.time_ns())+'.log')
    with log.open('w', encoding='utf-8') as output:
        result=subprocess.run([launcher,*command,'--config',str(config)],env=environment,stdout=output,stderr=output,timeout=30)
    assert result.returncode==expected, f'{phase}: exit={result.returncode}, expected={expected}'
    service_errors = {
        '[Service] An error occurred while sending the request.': 'send-request',
        '[Service] The SSL connection could not be established, see inner exception.': 'ssl-connect',
        '[Service] Application did not remain running.': 'payload-exited',
        '[Service] Health check failed; manual recovery is required.': 'health-status',
    }
    for line in reversed(log.read_text(encoding='utf-8',errors='replace').splitlines()):
        if line.startswith('[Service]'):
            return service_errors.get(line, 'other-service-error')
    return 'no-service-error'

def recover(phase):
    run('runtime','recover','--confirm-stopped','--service-selection','--version','1',expected=0,phase=phase)

child=None
try:
    failure=run('service','--once',expected=1,phase='health-failure')
    assert health_entered.is_set(), (
        f'health-failure: health endpoint not reached, serviceError={failure}, tlsConnected={tls_server.tls_connected.is_set()}, '
        f'manifestRequested={tls_server.manifest_requested.is_set()}, manifestSent={tls_server.manifest_sent.is_set()}, '
        f'signatureSent={tls_server.signature_sent.is_set()}, payloadSent={tls_server.payload_sent.is_set()}'
    )
    assert json.loads(snapshot.read_text(encoding='utf-8'))['phase']==2
    deadline=time.monotonic()+2
    while not payload.started.exists() and time.monotonic()<deadline: time.sleep(.02)
    assert payload.started.exists() and not payload.ended.exists(), 'payload killed/failed'
    payload.finish(runtime,15)
    before=snapshot.read_bytes()
    run('service','--once',expected=1,phase='health-failure-fence')
    assert before==snapshot.read_bytes()
    recover('health-failure-recovery')
    for mode in ('timeout','disconnect'):
        health_mode=mode; health_entered.clear()
        payload.reset()
        run('service','--once',expected=1,phase=mode)
        assert health_entered.is_set(), f'{mode}: health endpoint not reached'
        assert json.loads(snapshot.read_text(encoding='utf-8'))['phase']==2
        payload.finish(runtime,15)
        recover(mode+'-recovery')
    health_mode='hold'; health_entered.clear()
    payload.reset()
    with (root/'crash-service.log').open('w',encoding='utf-8') as output:
        child=subprocess.Popen([launcher,'service','--once','--config',str(config)],env=environment,stdout=output,stderr=output)
    deadline=time.monotonic()+15
    while not health_entered.wait(.05):
        assert child.poll() is None, f'crash-barrier: service exited before health, exit={child.returncode}'
        assert time.monotonic()<deadline, 'crash-barrier: health never reached'
    child.kill(); child.wait(timeout=5); release_health.set()
    assert json.loads(snapshot.read_text(encoding='utf-8'))['phase']==1,'crash lost startup barrier'
    payload.finish(runtime,15)
    run('service','--once',expected=1,phase='crash-recovery-fence')
    recover('crash-recovery')
    health_mode='ok'; health_entered.clear()
    payload.reset()
    run('service','--once',expected=0,phase='healthy-after-recovery')
    assert health_entered.is_set()
    payload.finish(runtime,15)
    assert json.loads(snapshot.read_text(encoding='utf-8'))['phase']==0
    print('PASS: health failure, natural payload completion, service process crash, durable barrier and explicit recovery')
finally:
    payload.release_if_installed()
    release_health.set()
    if child and child.poll() is None: child.kill(); child.wait(timeout=5)
    server.shutdown(); server.server_close()
    tls_server.shutdown();tls_server.server_close()
