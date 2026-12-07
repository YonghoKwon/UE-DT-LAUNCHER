using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace UeDtLauncher.Distribution;

internal static class RolloutServiceIdentity
{
    private const string Header = "X-UE-DT-Service-Build";
    private static readonly string Build = Marker(typeof(RolloutServiceIdentity).Module.ModuleVersionId, AppContext.BaseDirectory);

    internal static void WriteHeader(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip))
            context.Response.Headers[Header] = Build;
    }

    internal static async Task<string?> CheckAsync(DistributionSettings settings, string serverDirectory, string? version)
    {
        if (settings.AuthenticationMode is not ("bearer" or "request-signature-v1"))
            return "지원하지 않는 서버 인증 모드";
        if (settings.AuthenticationMode == "bearer" &&
            (!Uri.TryCreate(settings.PublicUrl, UriKind.Absolute, out var origin) || origin.Scheme != "https"))
            return "Bearer 서버에 HTTPS 공개 주소 필요";
        if (!Uri.TryCreate(settings.ListenUrl, UriKind.Absolute, out var listen) ||
            listen.Scheme is not ("http" or "https") || listen.UserInfo.Length != 0 ||
            !IPAddress.TryParse(listen.Host, out var ip) || !IPAddress.IsLoopback(ip))
            return "로컬 배포 서비스 주소 오류";

        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(3) };
        var catalog = new Uri(listen, "/api/v1/catalog");
        try
        {
            using var response = await client.GetAsync(catalog, HttpCompletionOption.ResponseHeadersRead);
            if (!IsCatalog(response)) return "로컬 Catalog 응답 오류";
            if (response.Headers.TryGetValues(Header, out var headers))
            {
                using var file = File.OpenRead(Path.Combine(serverDirectory, "UeDtLauncher.DistributionServer.dll"));
                using var assembly = new PEReader(file);
                var metadata = assembly.GetMetadataReader();
                var expected = Marker(metadata.GetGuid(metadata.GetModuleDefinition().Mvid), serverDirectory);
                return headers.SequenceEqual([expected], StringComparer.Ordinal) ? null : "실행 중인 서비스와 활성 게시본이 다릅니다";
            }
            if (!OperatingSystem.IsLinux() || !Version.TryParse(version, out var legacy) || legacy >= new Version(1, 1, 5))
                return "실행 중인 서비스의 게시본 표식을 확인할 수 없습니다";
            return await CheckLegacyAsync(client, catalog, ip, Path.Combine(serverDirectory, "UeDtLauncher.DistributionServer"));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        { return "로컬 배포 서비스 응답 없음"; }
    }

    private static bool IsCatalog(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Unauthorized && response.Headers.CacheControl?.NoStore == true;

    private static string Marker(Guid module, string directory)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{module:N}\n{path}")));
    }

    private static async Task<string?> CheckLegacyAsync(HttpClient client, Uri catalog, IPAddress ip, string executable)
    {
        const string mismatch = "이전 버전 서비스가 활성 게시본에서 실행 중인지 확인할 수 없습니다";
        try
        {
            var before = await ReadLegacyListenerAsync(ip, catalog.Port);
            if (before is null || before.Value.Executable != executable) return mismatch;
            using var response = await client.GetAsync(catalog, HttpCompletionOption.ResponseHeadersRead);
            if (!IsCatalog(response) || response.Headers.Contains(Header)) return mismatch;
            return await ReadLegacyListenerAsync(ip, catalog.Port) == before ? null : mismatch;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or InvalidOperationException)
        { return mismatch; }
    }

    private static async Task<(string Pid, string Start, string Executable)?> ReadLegacyListenerAsync(IPAddress ip, int port)
    {
        var info = new ProcessStartInfo("ss") { UseShellExecute = false, RedirectStandardOutput = true };
        info.ArgumentList.Add("-H");
        info.ArgumentList.Add("-ltnp");
        info.ArgumentList.Add($"sport = :{port.ToString(CultureInfo.InvariantCulture)}");
        using var process = Process.Start(info)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        string output;
        try
        {
            output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            return null;
        }
        if (process.ExitCode != 0) return null;
        var pids = new List<string>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 5 || !IPEndPoint.TryParse(fields[3], out var endpoint) || !endpoint.Address.Equals(ip))
                continue;
            var matches = Regex.Matches(line, @"\bpid=([0-9]+),");
            if (matches.Count != 1) return null;
            pids.Add(matches[0].Groups[1].Value);
        }
        if (pids.Count != 1) return null;
        var proc = "/proc/" + pids[0];
        var stat = File.ReadAllText(proc + "/stat");
        var tail = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var exe = new FileInfo(proc + "/exe").LinkTarget;
        return tail.Length > 19 && tail[0] != "Z" && exe is not null ? (pids[0], tail[19], exe) : null;
    }
}
