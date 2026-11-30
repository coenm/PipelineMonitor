namespace PipelineMonitor.AzureDevOps;

using System.Globalization;
using System.Text.RegularExpressions;

public sealed record AzureDevOpsLink(string Organization, string Project, int? DefinitionId, int? RunId)
{
    public static string NormalizeOrganization(string value)
    {
        string name = value.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(name, @"^[a-z0-9][a-z0-9-]{0,49}$", RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("Enter the Azure DevOps organization name, not a URL.");
        }
        return name;
    }

    public static AzureDevOpsLink Parse(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
        {
            throw new ArgumentException("Use an HTTPS Azure DevOps pipeline or run link.");
        }
        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        string organization;
        int offset;
        if (uri.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length < 3)
            {
                throw new ArgumentException("The link must include an organization, project and _build page.");
            }
            organization = NormalizeOrganization(parts[0]);
            offset = 1;
        }
        else if (uri.Host.EndsWith(".visualstudio.com", StringComparison.OrdinalIgnoreCase))
        {
            organization = NormalizeOrganization(uri.Host[..^".visualstudio.com".Length]);
            offset = parts.Length > 0 && parts[0].Equals("DefaultCollection", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }
        else
        {
            throw new ArgumentException("Only dev.azure.com and organization.visualstudio.com are supported.");
        }
        if (parts.Length < offset + 2 || parts[offset + 1] != "_build")
        {
            throw new ArgumentException("Use a pipeline or run link containing /project/_build.");
        }
        ValidateProject(parts[offset]);
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = item.Split('=', 2);
            string key = Uri.UnescapeDataString(pair[0]);
            if (!query.TryAdd(key, pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : string.Empty))
            {
                throw new ArgumentException("The link contains duplicate query parameters.");
            }
        }
        int? definition = ReadId(query, "definitionId");
        int? run = ReadId(query, "buildId");
        if (definition is null && run is null)
        {
            throw new ArgumentException("The link must contain a definitionId or buildId.");
        }
        return new(organization, parts[offset], definition, run);
    }

    public static void ValidateProject(string project)
    {
        if (string.IsNullOrWhiteSpace(project) || project is "." or ".." ||
            project.IndexOfAny(['/', '\\', '\r', '\n']) >= 0 || project.Any(char.IsControl))
        {
            throw new ArgumentException("Enter a valid Azure DevOps project name or ID.");
        }
    }

    public static Uri ProjectUri(string organization, string project, string relativePath)
    {
        ValidateProject(project);
        return new Uri($"https://dev.azure.com/{NormalizeOrganization(organization)}/{Uri.EscapeDataString(project)}/{relativePath}");
    }

    public static Uri BrowserUri(string organization, string project, int definitionId, int? runId = null) =>
        ProjectUri(organization, project, runId is int id
            ? $"_build/results?buildId={id}&view=results"
            : $"_build?definitionId={definitionId}");

    public static Uri StageBrowserUri(string organization, string project, int runId, string timelineRecordId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timelineRecordId);
        return ProjectUri(organization, project,
            $"_build/results?buildId={runId}&view=logs&s={Uri.EscapeDataString(timelineRecordId)}");
    }

    private static int? ReadId(Dictionary<string, string> query, string name)
    {
        if (!query.TryGetValue(name, out string? value))
        {
            return null;
        }
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0)
        {
            throw new ArgumentException($"{name} must be a positive integer.");
        }
        return id;
    }
}
