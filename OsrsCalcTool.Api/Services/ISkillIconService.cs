namespace OsrsCalcTool.Api.Services;

public interface ISkillIconService
{
    Task<string?> GetOrFetchIconUriAsync(string skillName, CancellationToken ct = default);
}
