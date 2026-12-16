using System.Text.RegularExpressions;
using DeployBox.Orchestrator.Models;

namespace DeployBox.Orchestrator.Services;

/// <summary>
/// Defense in depth for jobs popped off the Redis queue. The queue is the
/// orchestrator's only input, and anything that can reach Redis can push to
/// it — so every field that ends up in a file path, an nginx config, a
/// container name or an image reference is re-validated here instead of
/// trusting the Next.js app to have done it.
/// </summary>
public static partial class PayloadValidator
{
    // Must stay in sync with client/server/validations/projects.ts.
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "www", "api", "admin", "app", "mail", "smtp", "ftp", "ns1", "ns2", "cdn", "static",
        "status", "docs", "blog", "auth", "login", "dashboard", "default", "localhost",
        "deploybox", "client", "orchestrator", "gateway", "nginx", "redis", "postgres", "db",
        "documind", "fintransfer", "logitrack", "randevum", "randevum-pet", "watchlight",
    };

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{1,61}[a-z0-9])$")]
    private static partial Regex SubdomainRegex();

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex RepoRegex();

    [GeneratedRegex("^[A-Za-z0-9._/-]{1,255}$")]
    private static partial Regex BranchRegex();

    [GeneratedRegex("^[a-z0-9-]+:[A-Za-z0-9_.-]{1,128}$")]
    private static partial Regex ImageSuffixRegex();

    public static bool IsValidSubdomain(string? subdomain)
    {
        if (string.IsNullOrEmpty(subdomain) || !SubdomainRegex().IsMatch(subdomain)) return false;
        if (Reserved.Contains(subdomain)) return false;
        return !Reserved.Any(r => r.Length >= 5 && subdomain.StartsWith(r + "-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns null when valid, otherwise a reason.</summary>
    public static string? Validate(DeploymentPayload p)
    {
        if (!Guid.TryParse(p.DeploymentId, out _)) return "invalid DeploymentId";
        if (!Guid.TryParse(p.ProjectId, out _)) return "invalid ProjectId";
        if (!IsValidSubdomain(p.Subdomain)) return $"invalid or reserved subdomain '{p.Subdomain}'";

        if (string.Equals(p.TriggerType, "teardown", StringComparison.OrdinalIgnoreCase)) return null;

        // Only GitHub "owner/repo" — never a URL or a local filesystem path.
        if (!RepoRegex().IsMatch(p.RepoFullName ?? "") || p.RepoFullName!.Contains("..")) return "invalid RepoFullName";
        if (!string.IsNullOrEmpty(p.Branch) && (!BranchRegex().IsMatch(p.Branch) || p.Branch.Contains(".."))) return "invalid Branch";
        if (p.ContainerPort is < 1 or > 65535) return "invalid ContainerPort";

        // A job may only reference images this project built itself, never an
        // arbitrary image from a registry or another tenant.
        if (!string.IsNullOrEmpty(p.ImageTag) && p.ImageTag != "latest")
        {
            var prefix = $"deploybox/{p.Subdomain}:";
            if (!p.ImageTag.StartsWith(prefix, StringComparison.Ordinal) ||
                !ImageSuffixRegex().IsMatch(p.ImageTag["deploybox/".Length..]))
            {
                return "ImageTag does not belong to this project";
            }
        }

        if (p.EnvVars is { Length: > 64 * 1024 }) return "EnvVars too large";
        return null;
    }
}
