namespace UeDtLauncher;

public static class EnrollmentRejection
{
    public const string ExistingName = "이 PC 이름은 이미 사용 중입니다. 새 이름으로 등록을 다시 요청하세요.";
    public const string RevokedName = "폐기된 PC 이름입니다. 새 이름으로 등록을 다시 요청하세요.";
    public const string ExistingKey = "이미 쓰는 키입니다. 새 이름으로 등록을 다시 요청하세요.";
    public const string DifferentRegistration = "등록 정보가 다릅니다. 새 이름으로 등록을 다시 요청하세요.";

    internal static string? NameConflictReason(string? message) => message?.Trim() switch
    {
        ExistingName => ExistingName,
        RevokedName => RevokedName,
        ExistingKey => ExistingKey,
        DifferentRegistration => DifferentRegistration,
        _ => null
    };
}
