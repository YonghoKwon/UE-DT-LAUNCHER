namespace UeDtLauncher.Gui;

internal sealed record LauncherUiOperationContext(bool Managed, string ProjectId, string Environment,
    string Channel, string Platform, string VersionPolicy, string? RequestedVersion, ReleaseSelection? Selection)
{
    internal void Pin(LauncherConfig config)
    {
        if(config.IsManagedDeployment!=Managed || config.ProjectId!=ProjectId)
            throw new InvalidDataException("Launcher operation mode/project changed.");
        config.Environment=Environment;config.Channel=Channel;config.TargetPlatform=Platform;
        if(Selection is not null)
        {
            Selection.Validate();
            if(Selection.ProjectId!=ProjectId || Selection.Environment!=Environment || Selection.Channel!=Channel || Selection.Platform!=Platform)
                throw new InvalidDataException("Launcher release context is inconsistent.");
            config.VersionPolicy="exact";config.RequestedVersion=Selection.Version;
        }
        else {config.VersionPolicy=VersionPolicy;config.RequestedVersion=RequestedVersion;}
    }
    internal void Validate(LauncherUiOperationResult result)
    {
        if(result.Config.IsManagedDeployment!=Managed || result.Config.ProjectId!=ProjectId ||
            result.Config.Environment!=Environment || result.Config.Channel!=Channel || result.Config.TargetPlatform!=Platform ||
            (Selection is not null && (result.Selection!=Selection || result.Config.SelectedRelease!=Selection)))
            throw new InvalidDataException("Operation returned a different release or mode.");
    }
}

internal sealed record LauncherUiOperationResult(LauncherConfig Config, ReleaseSelection? Selection,
    ManagedProjectStatus Status, RuntimeObservation? Runtime,LauncherUiCompletion Completion=LauncherUiCompletion.Checked,
    LauncherUiPostCommitFailure? FollowUpFailure=null, Task? SupervisorExited = null,
    DirectManifestLaunchIdentity? DirectManifest = null, RuntimeLaunchWarning? LaunchWarning = null);
internal sealed record LauncherUiPostCommitFailure(string Stage,Exception Error);
internal enum LauncherUiCompletion{Checked,Completed,CommittedLaunchSkipped,CommittedRefreshRequired}
internal enum LauncherTroubleshootAction { OfferInstall, Complete, Repair }
internal enum LauncherRestoreDisposition { Applied,InspectionRequired,Unknown }
internal sealed record LauncherRestoreResult(LauncherRestoreDisposition Disposition,Exception? Error=null)
{
    internal static LauncherRestoreResult FromManaged(ManagedAgentResponse response,ReleaseSelection? expected)
    {
        if(!response.Success)
        {
            var code=response.ErrorCode??response.Status;
            if(response.Runtime is not null || code is "backup-preview-changed" or "no-backup" or "client-upgrade-required")response.ThrowIfFailed();
            return new(LauncherRestoreDisposition.Unknown,new AgentOperationException(code,response.CorrelationId,response.Message));
        }
        if(response.SelectedRelease!=expected)return new(LauncherRestoreDisposition.Unknown,new InvalidDataException("Restore selection was not confirmed."));
        return new(response.InstallationCommitted==true && response.ProjectStatus is null?LauncherRestoreDisposition.InspectionRequired:LauncherRestoreDisposition.Applied);
    }
}
internal sealed class LauncherUiCancelledException(OperationStatus operation, bool? retainedPartialDownload = null):OperationCanceledException("Launcher operation cancelled")
{
    internal OperationStatus Operation {get;}=operation;
    internal bool? RetainedPartialDownload {get;}=retainedPartialDownload;
}
internal sealed class LauncherUiManagedResultUnknownException(Exception cause) :
    IOException("The update service result could not be confirmed.", cause);

internal interface ILauncherUiBackend
{
    Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context,LauncherConfig config,Action<LauncherProgress> progress,CancellationToken token=default);
    Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context,LauncherConfig config,bool repair,bool launch,Action<LauncherProgress> progress,FileLogger? logger,CancellationToken token=default);
    Task<LauncherUiOperationResult> LaunchInstalledAsync(LauncherUiOperationContext context,
        LauncherUiOperationResult installation, CancellationToken token = default) =>
        throw new NotSupportedException("The launcher backend does not support explicit execution.");
    Task<RuntimeObservation?> ReadAuthorizedRuntimeAsync(LauncherUiOperationContext context, LauncherConfig config,
        CancellationToken token = default, Action<LauncherProgress>? progress = null) =>
        Task.FromResult<RuntimeObservation?>(null);
    Task<RuntimeObservation?> ReadTrackedRuntimeAsync(LauncherUiOperationContext context, LauncherConfig config, CancellationToken token = default) =>
        ReadAuthorizedRuntimeAsync(context, config, token);
}
internal sealed class LauncherUiBackend : ILauncherUiBackend
{
    public Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context,LauncherConfig config,Action<LauncherProgress> progress,CancellationToken token=default)=>LauncherUiOperations.CheckAsync(context,config,progress,token);
    public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context,LauncherConfig config,bool repair,bool launch,Action<LauncherProgress> progress,FileLogger? logger,CancellationToken token=default)=>LauncherUiOperations.ExecuteAsync(context,config,repair,launch,progress,logger,token);
    public Task<LauncherUiOperationResult> LaunchInstalledAsync(LauncherUiOperationContext context,
        LauncherUiOperationResult installation, CancellationToken token = default) =>
        LauncherUiOperations.LaunchInstalledAsync(context, installation, token);
    public Task<RuntimeObservation?> ReadAuthorizedRuntimeAsync(LauncherUiOperationContext context, LauncherConfig config,
        CancellationToken token = default, Action<LauncherProgress>? progress = null) =>
        LauncherUiOperations.ReadAuthorizedRuntimeAsync(context, config, token, progress: progress);
    public Task<RuntimeObservation?> ReadTrackedRuntimeAsync(LauncherUiOperationContext context, LauncherConfig config, CancellationToken token = default) =>
        LauncherUiOperations.ReadTrackedRuntimeAsync(context, config, token);
}

internal static class LauncherUiOperations
{
    internal static bool CanResume(OperationStatus? operation, ReleaseSelection? selection) =>
        selection is not null && operation?.Selection == selection &&
        operation.Phase is "Cancelled" or "Interrupted" or "Failed" &&
        operation.ManifestSha256 is { Length: 64 } digest && digest.All(char.IsAsciiHexDigit);

    internal static OperationStatus? BindResume(LauncherUiOperationContext context,LauncherConfig config)
    {
        var resumed=config.UiResumeOperation;
        if(resumed is null)return null;
        if(!CanResume(resumed,context.Selection))throw new InvalidDataException("재개할 작업과 선택한 배포가 다릅니다.");
        config.RepairMode=resumed.Command=="repair";config.LaunchAfterUpdate=false;config.ExpectedResumeManifestSha256=resumed.ManifestSha256;
        if (!context.Managed)
            config.SimpleSourceMatch = config.RepairMode ? SimpleInstallSourceMatch.Exact : SimpleInstallSourceMatch.SameTrack;
        return resumed;
    }
    internal static LauncherTroubleshootAction TroubleshootAction(ManagedProjectStatus status) =>
        !status.IsInstalled ? LauncherTroubleshootAction.OfferInstall : status.UpdateRequired ? LauncherTroubleshootAction.Repair : LauncherTroubleshootAction.Complete;

    internal static async Task<LauncherUiOperationResult> LaunchInstalledAsync(LauncherUiOperationContext context,
        LauncherUiOperationResult installation, CancellationToken token)
    {
        context.Validate(installation);
        if (!installation.Status.IsInstalled || installation.Status.UpdateRequired)
            throw new InvalidOperationException("선택한 배포를 먼저 설치하거나 업데이트해 주세요.");
        var runtime = LauncherDashboardViewModel.RequireRuntimeObservation(installation.Runtime);
        if (runtime.State != RuntimeState.Quiescent) throw new RuntimeBlockedException(runtime);

        var config = installation.Config;
        if (context.Selection is null)
        {
            config.RequestedVersion = installation.Status.InstalledVersion
                ?? throw new InvalidDataException("설치 버전을 확인할 수 없습니다. 상태를 다시 확인해 주세요.");
            config.VersionPolicy = "exact";
        }
        var directManifest = !context.Managed && string.IsNullOrWhiteSpace(config.CatalogUrl)
            ? installation.DirectManifest ?? throw new InvalidDataException("서명된 배포 상태를 다시 확인해 주세요.")
            : null;
        if (directManifest is not null &&
            !string.Equals(directManifest.Version, installation.Status.InstalledVersion, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("점검한 배포와 설치 버전이 다릅니다. 상태를 다시 확인해 주세요.");
        // Ticket creation reads and writes the locked runtime state synchronously.
        var launch = await Task.Run(() => RuntimeLauncher.LaunchWithObservationAsync(config, token, directManifest), token);
        var supervisorExited = ObserveSupervisorExitAsync(launch.Supervisor);
        var tracked = context with { Selection = config.SelectedRelease };
        try
        {
            runtime = LauncherDashboardViewModel.RequireRuntimeObservation(
                await ReadTrackedRuntimeAsync(tracked, config, CancellationToken.None));
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            // Starting the supervisor succeeded. A later read can only change our observation.
            runtime = new(RuntimeState.Unknown, "runtime-observation-unavailable", "프로그램 실행 상태를 다시 확인해 주세요.");
        }
        return installation with { Selection = config.SelectedRelease, Runtime = runtime,
            Completion = LauncherUiCompletion.Completed, SupervisorExited = supervisorExited, LaunchWarning = launch.Warning };
    }

    internal static async Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context,
        LauncherConfig config, Action<LauncherProgress> progress, CancellationToken token=default)
    {
        context.Pin(config);
        if(context.Managed)
        {
            var response=await new ManagedAgentClient().SendStreamingAsync("check",context.ProjectId,
                value=>progress(value.ToLauncherProgress()),timeout:TimeSpan.FromMinutes(5),cancellationToken:token,selection:context.Selection);
            response.ThrowIfFailed();
            BindManagedSelection(context,config,response);
            return new(config,config.SelectedRelease,response.ProjectStatus ?? throw new InvalidDataException("설치 상태를 확인할 수 없습니다."),response.Runtime);
        }
        return await Task.Run(async ()=>
        {
            using var http=SecureHttpClientFactory.Create(config, new DistributionReadRetry(seconds =>
                progress(DistributionReadRetry.WaitProgress(seconds))));
            await CatalogResolver.ResolveAsync(config,http,(s,m,p)=>progress(new(s,m,p)),token,
                forLocationEdit: false, retryUnavailable: true);
            var document=await ManifestDownloader.DownloadAsync(config,http,cancellationToken:token);
            var status=await ManagedProjectStatusInspector.InspectAsync(config,document.Manifest,token);
            var directManifest = string.IsNullOrWhiteSpace(config.CatalogUrl) && document.SignatureVerified
                ? new DirectManifestLaunchIdentity(document.Manifest.Version, ResumeCache.Digest(document.Json)) : null;
            var result = new LauncherUiOperationResult(config, config.SelectedRelease, status, RuntimeStore.Observe(config),
                DirectManifest: directManifest);
            context.Validate(result);return result;
        },token);
    }

    internal static async Task<RuntimeObservation?> ReadAuthorizedRuntimeAsync(LauncherUiOperationContext context,
        LauncherConfig config, CancellationToken token, ManagedAgentClient? agent = null, Action<LauncherProgress>? progress = null)
    {
        var selection = context.Selection ?? throw new InvalidDataException("Runtime inspection requires an exact release.");
        context.Pin(config);
        if (context.Managed)
        {
            var client = agent ?? new ManagedAgentClient();
            var authorization = await client.SendStreamingAsync("catalog", null,
                value => progress?.Invoke(value.ToLauncherProgress()), timeout: TimeSpan.FromMinutes(5), cancellationToken: token);
            authorization.ThrowIfFailed();
            var catalog = authorization.Catalog ?? throw new InvalidDataException("The Agent did not return an authorized catalog.");
            var release = CatalogResolver.SelectRelease(catalog, config);
            if (new ReleaseSelection(context.ProjectId, release.Environment, release.Channel, release.Platform, release.Version) != selection)
                throw new InvalidDataException("The authorized runtime release changed.");
            ManagedClientContext.Bind(config, selection);
            var response = await client.SendRuntimeAsync("runtime-inspect", config, cancellationToken: token);
            response.ThrowIfFailed();
            return response.Runtime;
        }

        return await Task.Run(async () =>
        {
            using var http = SecureHttpClientFactory.Create(config, new DistributionReadRetry(seconds =>
                progress?.Invoke(DistributionReadRetry.WaitProgress(seconds))));
            await CatalogResolver.ResolveAsync(config, http, (s, m, p) => progress?.Invoke(new(s, m, p)), token,
                forLocationEdit: false, retryUnavailable: true);
            if (!config.CatalogAuthenticated || config.SelectedRelease != selection)
                throw new InvalidDataException("The runtime release is not authorized by the signed catalog.");
            return RuntimeStore.Observe(config);
        }, token);
    }

    internal static async Task<RuntimeObservation?> ReadTrackedRuntimeAsync(LauncherUiOperationContext context,
        LauncherConfig config, CancellationToken token)
    {
        // The completed check/launch supplied this already-bound target. Never resolve a different recommendation here.
        if (context.Managed != config.IsManagedDeployment || config.ProjectId != context.ProjectId ||
            config.Environment != context.Environment || config.Channel != context.Channel || config.TargetPlatform != context.Platform ||
            config.SelectedRelease != context.Selection)
            throw new InvalidDataException("The runtime inspection configuration does not match the tracked target.");
        if (context.Managed)
        {
            var response = await new ManagedAgentClient().SendRuntimeAsync("runtime-inspect", config, cancellationToken: token);
            response.ThrowIfFailed();
            return response.Runtime;
        }
        return await Task.Run(() => RuntimeStore.Observe(config), token);
    }

    private static async Task ObserveSupervisorExitAsync(System.Diagnostics.Process supervisor)
    {
        using (supervisor)
        {
            try { await supervisor.WaitForExitAsync().ConfigureAwait(false); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            { /* The runtime record, rather than the process handle, determines readiness. */ }
        }
    }

    internal static async Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context,
        LauncherConfig config,bool repair,bool launch,Action<LauncherProgress> progress,FileLogger? logger,CancellationToken token=default)
    {
        context.Pin(config);config.RepairMode=repair;config.LaunchAfterUpdate=launch;
        var resumed=BindResume(context,config);
        if(resumed is not null)
        {
            repair=resumed.Command=="repair";config.RepairMode=repair;config.LaunchAfterUpdate=false;launch=false;
        }
        if(context.Managed)
        {
            var client=new ManagedAgentClient();
            var sending = false;
            ManagedAgentResponse response;
            try
            {
                response = await client.SendCancellableAsync(resumed is null ? repair ? "repair" : "update" : "operation-resume",
                    context.ProjectId, value => progress(value.ToLauncherProgress()), () => sending = true,
                    context.Selection, token, resumed?.Id);
            }
            catch (Exception error) when (sending &&
                error is IOException or TimeoutException or OperationCanceledException or AgentOperationException { ErrorCode: "cancellation-unacknowledged" })
            {
                throw new LauncherUiManagedResultUnknownException(error);
            }
            if(response.Operation is {Phase:"Cancelled"} cancelled)throw new LauncherUiCancelledException(cancelled,response.RetainedPartialDownload);
            response.ThrowIfFailed();BindManagedSelection(context,config,response);
            RuntimeObservation? runtime=null;
            Task? supervisorExited = null;
            RuntimeLaunchWarning? launchWarning = null;
            var committed=response.InstallationCommitted==true || response.Operation?.Phase=="Completed";
            var completed=token.IsCancellationRequested?LauncherUiCompletion.CommittedLaunchSkipped:LauncherUiCompletion.Completed;
            if(launch&&!token.IsCancellationRequested)
            {
                try
                {
                    var started = await ManagedAppLauncher.LaunchWithObservationAsync(config, token);
                    supervisorExited = ObserveSupervisorExitAsync(started.Supervisor);
                    launchWarning = started.Warning;
                }
                catch(OperationCanceledException)when(committed){completed=LauncherUiCompletion.CommittedLaunchSkipped;}
                catch(Exception error)when(committed)
                {return CommittedFailure(config,response.ProjectStatus,"Launch",error);}
            }
            if(response.ProjectStatus is null && committed)
                return new(config,config.SelectedRelease,new(true,config.SelectedRelease?.Version,null,false,0,0,false),null,LauncherUiCompletion.CommittedRefreshRequired);
            try {var observed=await client.SendRuntimeAsync("runtime-inspect",config);observed.ThrowIfFailed();runtime=observed.Runtime;}
            catch(Exception)when(committed){return new(config,config.SelectedRelease,response.ProjectStatus!,null,LauncherUiCompletion.CommittedRefreshRequired);}
            return new(config,config.SelectedRelease,response.ProjectStatus ?? throw new InvalidDataException("설치 상태를 확인할 수 없습니다."),
                runtime,completed, SupervisorExited: supervisorExited, LaunchWarning: launchWarning);
        }
        return await Task.Run(async ()=>
        {
            using var configuration = config.PortableConfigGeneration?.OpenCurrent();
            var readRetry = new DistributionReadRetry(seconds =>
                progress(DistributionReadRetry.WaitProgress(seconds)));
            using var http=SecureHttpClientFactory.Create(config, readRetry);
            await CatalogResolver.ResolveAsync(config,http,(s,m,p)=>progress(new(s,m,p)),token,
                forLocationEdit: false, retryUnavailable: true);
            var registry=new OperationRegistry(Path.Combine(config.StateRootDir,"operations"));
            using var operation=registry.Begin(Guid.NewGuid().ToString("N"),RuntimeIdentities.Current(),config.SelectedRelease,token,repair?"repair":"update");
            LauncherEngine? running=null;
            var completionStage="Inspection";
            using var engine=new LauncherEngine(config,value=>
            {
                if(value.Stage is "Integration" or "Launch" or "Complete")completionStage=value.Stage;
                if(running?.ManifestSha256 is { } digest)operation.Bind(config.SelectedRelease,digest);
                if(value.Stage=="Download")operation.Phase("Downloading");else if(value.Stage=="Apply")operation.Phase("Applying");
                progress(value);
            },logger,echoToConsole:false,httpClient:null,readRetry);
            Task? supervisorExited = null;
            engine.SupervisorStarted = process => supervisorExited = ObserveSupervisorExitAsync(process);
            running=engine;
            try{await engine.RunAsync(operation.Token);operation.Finish(true);}
            catch(OperationCanceledException)when(engine.InstallationCommitted){operation.Finish(true);}
            catch(OperationCanceledException){operation.Finish(false);throw new LauncherUiCancelledException(operation.Status,engine.RetainedPartialDownload);}
            catch(Exception error)when(engine.InstallationCommitted)
            {operation.Finish(true);return CommittedFailure(config,null,completionStage,error);}
            catch{operation.Finish(engine.InstallationCommitted,failed:true);throw;}
            LauncherUiOperationResult result;
            try
            {
                var installed = await JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath);
                result = new(config, config.SelectedRelease,
                    new(true, installed.Version, installed.Version, false, 0, 0,
                        config.SimpleLayout is { } simple ? simple.ReadInstallation(simple.Previous) is not null
                            : BackupManager.List(config.BackupDir).Count > 0),
                    RuntimeStore.Observe(config),
                    token.IsCancellationRequested ? LauncherUiCompletion.CommittedLaunchSkipped : LauncherUiCompletion.Completed,
                    SupervisorExited: supervisorExited, LaunchWarning: engine.LaunchWarning);
            }
            catch (Exception error) when (engine.InstallationCommitted)
            {
                return CommittedFailure(config, null, "Inspection", error) with { SupervisorExited = supervisorExited };
            }
            context.Validate(result);return result;
        },token);
    }

    internal static LauncherUiOperationResult CommittedFailure(LauncherConfig config,ManagedProjectStatus? status,string stage,Exception error)=>
        new(config,config.SelectedRelease,status??new(true,config.SelectedRelease?.Version,null,false,0,0,false),null,
            LauncherUiCompletion.CommittedRefreshRequired,new(stage,error));

    private static void BindManagedSelection(LauncherUiOperationContext context,LauncherConfig config,ManagedAgentResponse response)
    {
        if(context.Selection is not null)
        {
            if(response.SelectedRelease!=context.Selection)throw new InvalidDataException("업데이트 서비스가 다른 배포를 선택했습니다.");
            ManagedClientContext.Bind(config,context.Selection);
        }
        response.ClientPresentation?.Validate(config.SelectedRelease);
        config.ManagedPresentation=response.ClientPresentation;
    }
}
