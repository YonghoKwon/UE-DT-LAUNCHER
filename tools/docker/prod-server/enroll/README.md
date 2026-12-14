# Reproduce PROD-06B locally

For product procedures, see [PC enrollment](../../../../docs/operations/server.md#등록-프로필과-pc-관리).

## Cutover address observation and portable enrollment

Run from the repository root with Docker Desktop in Linux mode. Use a fresh
private publish directory outside the repository. The test mounts the current
cutover vhost and include, runs the published server and CLI as the fixture's
synthetic operator account, and opens no host port.

```powershell
$publish = Join-Path $env:TEMP ('uedt-cutover-' + [guid]::NewGuid().ToString('N'))
$nginx = (Resolve-Path 'packaging/linux/dt-setup/nginx').Path
$case = (Resolve-Path 'tools/docker/prod-server/enroll/test-observation-cutover.py').Path
$global:LASTEXITCODE = $null
dotnet publish src/UeDtLauncher/UeDtLauncher.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o "$publish/linux"
$global:LASTEXITCODE = $null
dotnet publish src/UeDtLauncher.DistributionServer -c Release -r linux-x64 --self-contained true -o "$publish/server"
docker build -f tools/docker/prod-server/dt-setup.Dockerfile -t uedt-observation-rocky .
docker run --rm --mount "type=volume,target=/fixture" --mount "type=bind,source=$publish,target=/published,readonly" --mount "type=bind,source=$nginx/cutover/ue-dt-updates.conf,target=/fixture-cutover.conf,readonly" --mount "type=bind,source=$nginx/uedt-signed-proxy.inc,target=/etc/nginx/uedt-signed-proxy.inc,readonly" --mount "type=bind,source=$case,target=/test-observation.py,readonly" uedt-observation-rocky python3 /test-observation.py
```

Expected result is `PASS`. The test checks overwrite of external address
headers, missing or invalid direct backend headers, explicit operator address,
signed enrollment, and concurrent completion with different sessions. The
observed address remains advisory when a local process can reach the backend.

## Historical bulk enrollment

Run in PowerShell from the UE-DT-LAUNCHER repository root. The commands
publish the selected Git commit, using HEAD by default. Set the source SHA
explicitly when reproducing a saved cohort. Record the candidate SHA, connection count, and the full fixture results outside the repository.
Use an exclusive Docker Desktop Linux window and the 01D port bindings. The script checks Windows DNS, the fixed TCP bindings,
running containers and run ownership before starting the fixture.

Choose fresh output paths. Keep the publication and disposable server fixture
in the private directory. Only public enrollment bundles are copied out of
simulators. Each simulator stores its credential in its own writable layer.

```powershell

$report = 'C:/path/to/fresh-report'
$scriptRoot = (Resolve-Path 'tools/docker/prod-server/enroll').Path
$private = Join-Path $env:LOCALAPPDATA ('uedt-06b-' + [Guid]::NewGuid().ToString('N').Substring(0,10))
$runId = 'd06b' + [Guid]::NewGuid().ToString('N').Substring(0,10)
New-Item -ItemType Directory -Path $private,$report | Out-Null
$sha = (git rev-parse HEAD).Trim()
foreach ($rid in 'linux-x64','win-x64') {
    $global:LASTEXITCODE = $null
    python tools/publish_runtime_cohort.py --output "$private/$rid" --source-ref $sha --rid $rid
    if ($global:LASTEXITCODE -ne 0) { throw "Publish failed for $rid" }
}
Copy-Item -LiteralPath "$scriptRoot/catalog-proof" -Destination $private -Recurse
$core = "$private/linux-x64/source/src/UeDtLauncher.Core/bin/Release/net8.0/UeDtLauncher.Core.dll"
$global:LASTEXITCODE = $null
dotnet publish "$private/catalog-proof/CatalogProof.csproj" -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true "-p:FixtureCore=$core" -o "$private/catalog-proof-publish"
if ($global:LASTEXITCODE -ne 0) { throw 'Catalog proof publish failed' }

try {
    $global:LASTEXITCODE = $null
    python "$scriptRoot/reproduce.py" start --report $report --private $private --run-id $runId
    if ($global:LASTEXITCODE -ne 0) { throw 'Startup failed' }
    $global:LASTEXITCODE = $null
    python "$scriptRoot/reproduce.py" verify --report $report --private $private --run-id $runId
    if ($global:LASTEXITCODE -ne 0) { throw 'Verification failed' }
} finally {
    $global:LASTEXITCODE = $null
    python "$scriptRoot/reproduce.py" cleanup --report $report --private $private --run-id $runId
    if ($global:LASTEXITCODE -ne 0) { throw 'Inspect Docker cleanup evidence' }
}
```

The separate catalog proof loads the same published source cohort's Core
assembly and emits counts and release tuples only. The fixture records actual
HTTP status from the existing nginx access log, in addition to running the
published launcher CLI. Retain the report and remove the disposable private
directory after reviewing the cleanup inventory.

The enrollment image adds the Rocky `acl` package in its private build context. Before serve starts, setup seeds a named read-only ACL on the synthetic policy. G5 compares numeric `getfacl -c -n` output and requires the named entry before and after enrollment. Cleanup writes the resource inventory comparison and exits nonzero on G11 FAIL.
