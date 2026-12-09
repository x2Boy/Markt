using System.Text.Json;
using System.Text.Json.Serialization;

namespace Markt.Trakt;

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

internal sealed record DeviceCodeDto(string DeviceCode, string UserCode, string VerificationUrl, int ExpiresIn, int Interval);
internal sealed record TokenDto(string AccessToken, string RefreshToken, int ExpiresIn, long CreatedAt);
internal sealed record IdsDto(int? Trakt, string? Slug, string? Imdb, int? Tmdb, int? Tvdb);
internal sealed record MediaDto(string? Title, int? Year, int? Runtime, IdsDto? Ids);
internal sealed record SearchItemDto(string? Type, double? Score, MediaDto? Movie, MediaDto? Show);
internal sealed record EpisodeDto(int? Season, int? Number, string? Title, int? Runtime, IdsDto? Ids);
internal sealed record ScrobbleResponseDto(string? Action, double? Progress);
internal sealed record AvatarDto(string? Full);
internal sealed record UserImagesDto(AvatarDto? Avatar);
internal sealed record UserIdsDto(string? Slug, int? Trakt);
internal sealed record UserDto(string? Username, UserImagesDto? Images = null, UserIdsDto? Ids = null);
internal sealed record SeasonDto(int? Number, IdsDto? Ids);
internal sealed record SettingsDto(UserDto? User);
internal sealed record HistoryItemDto(long? Id, DateTimeOffset? WatchedAt);
internal sealed record CountsDto(int? Movies, int? Episodes);
internal sealed record HistoryAddResponseDto(CountsDto? Added);

