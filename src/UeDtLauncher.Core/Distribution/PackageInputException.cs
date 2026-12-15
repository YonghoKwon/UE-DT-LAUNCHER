namespace UeDtLauncher;

internal sealed class PackageInputException(string path, Exception error, int? exitCode = null) : Exception(SafeCause(error))
{
    internal const string Code = "package-input-invalid";
    internal int ExitCode { get; } = exitCode ?? (error is CliArgumentException usage ? usage.ExitCode : 1);
    internal string Path { get; } = path;
    internal string OperatorCause { get; } = Describe(error);

    internal static bool IsLocalFailure(Exception error) =>
        error is not LauncherSlotWriteException &&
        error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Text.Json.JsonException;

    internal static async Task<T> RunAsync<T>(string path, Func<Task<T>> operation)
    {
        try { return await operation(); }
        catch (Exception error) when (IsLocalFailure(error)) { throw new PackageInputException(path, error); }
    }

    private static string SafeCause(Exception error) => error switch
    {
        // Local file names and archive member names are shown only by the terminal renderer.
        CliArgumentException { Message: "--zip에 기존 ZIP 파일을 지정하세요." } usage => usage.Message,
        InvalidDataException data when data.Message.StartsWith("Required file is absent from ZIP:", StringComparison.Ordinal) =>
            "프로젝트 설정에 지정한 ZIP 내부 경로에 파일이 없습니다.",
        ReleaseDocumentSizeException => "release.json이 1 MiB를 넘습니다.",
        _ => "로컬 패키지 파일을 처리하지 못했습니다."
    };

    private static string Describe(Exception error) => error switch
    {
        PathTooLongException => "경로가 너무 깁니다.",
        FileNotFoundException or DirectoryNotFoundException => "파일 또는 폴더를 찾을 수 없습니다.",
        UnauthorizedAccessException => "파일을 읽거나 결과를 쓸 권한이 없습니다.",
        InvalidDataException { Message: "Central Directory corrupt." or "End of Central Directory record could not be found." } =>
            "ZIP이 손상됐습니다.",
        InvalidDataException data when data.Message.StartsWith("Required file is absent from ZIP:", StringComparison.Ordinal) =>
            "프로젝트 설정에 지정한 ZIP 내부 경로에 파일이 없습니다.",
        InvalidDataException { Message: "Invalid relative package path." } => "ZIP 내부 경로 형식이 올바르지 않습니다.",
        InvalidDataException { Message: "Source must be a UE folder or ZIP archive." } => "UE 패키징 폴더 또는 ZIP 파일이 필요합니다.",
        System.Text.Json.JsonException => "패키지 설명 파일의 JSON 형식이 올바르지 않습니다.",
        CliArgumentException usage when usage.Message.StartsWith("No matching Unreal", StringComparison.Ordinal) =>
            "Binaries 폴더에서 Unreal Shipping 또는 Development 실행 파일을 찾지 못했습니다.",
        CliArgumentException usage when usage.Message.StartsWith("Unreal package has multiple", StringComparison.Ordinal) =>
            "Unreal 실행 파일 후보가 여러 개입니다. 빌드 하나를 묶어 주세요. " + CandidatePaths(usage.Message),
        CliArgumentException usage when usage.Message.StartsWith("The Unreal package does not match", StringComparison.Ordinal) =>
            "지정한 빌드 또는 플랫폼과 실행 파일이 다릅니다. " + CandidatePaths(usage.Message),
        ReleaseDocumentSizeException => "release.json이 1 MiB를 넘습니다.",
        _ => error.Message
    };

    private static string CandidatePaths(string message) =>
        message.Split("Candidates: ", 2, StringSplitOptions.None).Last();
}
