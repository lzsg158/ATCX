namespace ATCX.Core.Radio;

public sealed record AircraftRadioProfile(
    string ProfileId,
    string DisplayName,
    IReadOnlyList<string> TitleContains,
    RadioAdapterKind AdapterKind,
    bool SupportsCom1,
    bool SupportsCom2,
    bool Supports25KhzSpacing,
    bool Supports833KhzSpacing,
    bool AllowAutomaticTuning,
    string Notes);

public sealed record AircraftRadioDetection(
    string AircraftTitle,
    AircraftRadioProfile? Profile,
    bool IsKnown,
    string Message);

/// <summary>
/// Conservative profile registry. A profile is selected only by an explicit title match.
/// Unknown aircraft remain read-only; never infer third-party compatibility from a generic title.
/// </summary>
public sealed class AircraftRadioProfileRegistry
{
    private readonly IReadOnlyList<AircraftRadioProfile> profiles;

    public AircraftRadioProfileRegistry(IEnumerable<AircraftRadioProfile>? profiles = null)
    {
        this.profiles = (profiles ?? Array.Empty<AircraftRadioProfile>()).ToArray();
    }

    public AircraftRadioDetection Detect(string? aircraftTitle)
    {
        var title = aircraftTitle?.Trim() ?? string.Empty;
        if (title.Length == 0)
            return new(title, null, false, "尚未读取到飞机标题；无线电写入保持禁用。");

        var matches = profiles
            .Where(p => p.TitleContains.Any(token =>
                !string.IsNullOrWhiteSpace(token) &&
                title.Contains(token, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        if (matches.Length != 1)
            return new(title, null, false,
                matches.Length > 1
                    ? "飞机匹配到多个适配配置，存在歧义；无线电写入保持禁用。"
                    : "未找到经过验证的机型适配配置；仅允许读取，调频请使用驾驶舱。");

        var profile = matches[0];
        return new(title, profile, true,
            profile.AllowAutomaticTuning
                ? $"已匹配适配配置：{profile.DisplayName}。自动调频仍需用户启用并确认。"
                : $"已匹配适配配置：{profile.DisplayName}。该配置未获准自动调频。");
    }

    public static AircraftRadioProfileRegistry Empty { get; } = new();
}
