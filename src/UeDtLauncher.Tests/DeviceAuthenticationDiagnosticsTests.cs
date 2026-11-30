using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[CollectionDefinition("Device authentication settings", DisableParallelization = true)]
public sealed class DeviceAuthenticationSettingsCollection;

[Collection("Device authentication settings")]
public sealed class DeviceAuthenticationDiagnosticsTests
{
    [Theory]
    [InlineData("credential-name-mismatch", "저장된 등록 이름과 설정 이름이 다릅니다")]
    [InlineData("credential-missing", "인증키를 찾을 수 없습니다")]
    [InlineData("signing-key-mismatch", "맞는 공개키를 확인할 수 없습니다")]
    public async Task OnlineDoctorAndGuiUseLocalFailureCode(string code, string message)
    {
        using var fixture = new Fixture();
        if (code == "credential-name-mismatch") fixture.Generate("stored-name", "configured-name");
        if (code == "credential-missing") fixture.Generate("unrelated", "other-key");
        if (code == "signing-key-mismatch")
        {
            fixture.Generate("configured-name", "pc-key");
            File.WriteAllText(fixture.Config.Security.TrustedSigningKeys[0].PublicKeyPath, "invalid PEM");
        }

        var failure = Assert.ThrowsAny<Exception>(() => SecureHttpClientFactory.Create(fixture.Config));
        var response = new ManagedAgentResponse { ErrorCode = LauncherFailure.Code(failure), CorrelationId = "support-123",
            Message = "C:\\protected\\fixture", AuthenticationIdentity = DeviceAuthenticationDiagnostics.IdentityFrom(failure) };
        var transported = Assert.Throws<AgentOperationException>(response.ThrowIfFailed);
        var gui = LauncherUiError.From(transported);
        Assert.Equal(code, gui.Code);
        Assert.Equal("support-123", gui.SupportId);
        Assert.Contains(message, gui.Message);
        Assert.DoesNotContain("protected", gui.Message);
        var report = await fixture.Doctor();
        var check = Assert.Single(report.Checks, c => c.Name == "catalog-online");
        Assert.Equal(code, check.Code);
        Assert.Contains(message, check.Message);
        Assert.NotEmpty(check.NextAction!);
        Assert.NotEmpty(report.SupportId!);
        if (code == "credential-name-mismatch")
        {
            Assert.Contains("stored-name", gui.Message);
            Assert.Contains("configured-name", check.NextAction);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnauthorizedRechecksLocalStoreAndReportsTheAttemptedIdentity(bool removeAfterSending)
    {
        using var fixture = new Fixture();
        fixture.Generate("configured-name", "distinct-pc-key");
        using var preflight = SecureHttpClientFactory.Create(fixture.Config);
        using var signed = new HttpClient(new DeviceSignatureHandler(fixture.Config,
            new RejectingTransport(() =>
            {
                if (removeAfterSending) DeviceCredentials.Delete("configured-name", fixture.Layout);
            })));
        var error = await Assert.ThrowsAsync<DeviceAuthenticationException>(() => signed.GetAsync(fixture.Config.CatalogUrl));
        var gui = LauncherUiError.From(error);
        Assert.Equal(removeAfterSending ? "credential-missing" : "authentication-failed", gui.Code);
        if (!removeAfterSending)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
            Assert.Contains("이름 configured-name, 키 ID distinct-pc-key", gui.Message);
        }
    }

    [Fact]
    public void AnInvalidIdentifierFromIpcDoesNotEnterGeneralGuidance()
    {
        var response = new ManagedAgentResponse { ErrorCode = "authentication-failed", CorrelationId = "support-123",
            AuthenticationIdentity = new("C:\\protected", "pc-key") };
        var gui = LauncherUiError.From(Assert.Throws<AgentOperationException>(response.ThrowIfFailed));
        Assert.Equal("support-123", gui.SupportId);
        Assert.DoesNotContain("protected", gui.Message);
        Assert.DoesNotContain("pc-key", gui.Message);
    }

    private sealed class RejectingTransport(Action beforeRejecting) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/challenge")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = JsonContent.Create(new AuthChallenge("fixture-challenge"), options: JsonFiles.Options) });
            beforeRejecting();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "uedt-auth-diagnostics-" + Guid.NewGuid().ToString("N"));
        private readonly string? oldRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");
        internal LauncherConfig Config { get; }
        internal ManagedLauncherPathLayout Layout => ManagedLauncherPathLayout.Current();

        internal Fixture()
        {
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", root);
            var publicKey = Path.Combine(root, "publication.pem");
            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(publicKey, signingKey.ExportSubjectPublicKeyInfoPem());
            Config = LauncherConfigurationTemplates.Distribution(new(ServerUrl: "http://127.0.0.1:1",
                DeploymentMode: "portable", CredentialName: "configured-name", PublicKeyPath: publicKey));
        }

        internal void Generate(string name, string keyId) => DeviceCredentials.Generate(name, keyId, Layout);

        internal async Task<DoctorReport> Doctor()
        {
            var configPath = Path.Combine(root, "launcher.json");
            await JsonFiles.WriteAsync(configPath, Config);
            return await LauncherDoctor.RunAsync(configPath, online: true);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", oldRoot);
            Directory.Delete(root, true);
        }
    }
}
