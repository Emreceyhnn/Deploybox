using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DeployBox.Orchestrator.Services;

public interface INginxConfigService
{
    Task<string> GenerateConfigAsync(string subdomain, string containerIp, int containerPort);
    Task CreateAndEnableConfigAsync(string subdomain, string containerIp, int containerPort, CancellationToken cancellationToken = default);
    Task RemoveConfigAsync(string subdomain, CancellationToken cancellationToken = default);
    Task ReloadNginxAsync(CancellationToken cancellationToken = default);
}

public class NginxConfigService : INginxConfigService
{
    // Every tenant vhost lives in its own namespace inside the shared conf.d,
    // so a tenant subdomain can never overwrite another site's config file
    // (e.g. subdomain "deploybox" used to clobber deploybox.conf itself).
    public const string ConfigFilePrefix = "dbx-";

    private readonly ILogger<NginxConfigService> _logger;
    private readonly string _templatePath;
    private readonly string _confDir;
    private readonly string _appDomain;

    public NginxConfigService(ILogger<NginxConfigService> logger, IConfiguration? configuration = null)
        : this(logger, null, null, configuration?["AppDomain"] ?? Environment.GetEnvironmentVariable("APP_DOMAIN"))
    {
    }

    public NginxConfigService(
        ILogger<NginxConfigService> logger,
        string? templatePath,
        string? confDir,
        string? appDomain = null)
    {
        _logger = logger;
        _templatePath = templatePath ?? Path.Combine(AppContext.BaseDirectory, "Templates", "nginx-site.conf.template");

        // gateway-nginx does a flat `include /etc/nginx/conf.d/*.conf`; the
        // orchestrator shares that directory via a volume mount.
        var defaultConfDir = OperatingSystem.IsLinux() ? "/etc/nginx/conf.d" : Path.Combine(AppContext.BaseDirectory, "nginx", "conf.d");
        _confDir = confDir ?? defaultConfDir;
        _appDomain = string.IsNullOrWhiteSpace(appDomain) ? "emreceyhan.xyz" : appDomain.Trim();
    }

    private string ConfigPathFor(string subdomain)
    {
        if (!PayloadValidator.IsValidSubdomain(subdomain))
        {
            throw new ArgumentException($"Refusing to write nginx config for invalid subdomain '{subdomain}'.");
        }

        var confDir = Directory.Exists(_confDir) ? _confDir : Path.Combine(AppContext.BaseDirectory, "nginx", "conf.d");
        Directory.CreateDirectory(confDir);
        return Path.Combine(confDir, $"{ConfigFilePrefix}{subdomain}.conf");
    }

    public async Task<string> GenerateConfigAsync(string subdomain, string containerIp, int containerPort)
    {
        // These values are interpolated into nginx syntax — validate each one
        // so nothing can inject directives (e.g. `alias` to the cert dir).
        if (!PayloadValidator.IsValidSubdomain(subdomain)) throw new ArgumentException("invalid subdomain");
        if (!IPAddress.TryParse(containerIp, out _)) throw new ArgumentException("invalid container IP");
        if (containerPort is < 1 or > 65535) throw new ArgumentException("invalid container port");

        var templateFile = _templatePath;
        if (!File.Exists(templateFile))
        {
            var devTemplatePath = Path.Combine(Directory.GetCurrentDirectory(), "Templates", "nginx-site.conf.template");
            templateFile = File.Exists(devTemplatePath)
                ? devTemplatePath
                : throw new FileNotFoundException($"Nginx template file not found: {_templatePath}");
        }

        var content = await File.ReadAllTextAsync(templateFile);
        return content
            .Replace("{{SUBDOMAIN}}", subdomain)
            .Replace("{{APP_DOMAIN}}", _appDomain)
            .Replace("{{CONTAINER_IP}}", containerIp)
            .Replace("{{CONTAINER_PORT}}", containerPort.ToString());
    }

    public async Task CreateAndEnableConfigAsync(string subdomain, string containerIp, int containerPort, CancellationToken cancellationToken = default)
    {
        var configContent = await GenerateConfigAsync(subdomain, containerIp, containerPort);
        var configPath = ConfigPathFor(subdomain);
        var previous = File.Exists(configPath) ? await File.ReadAllTextAsync(configPath, cancellationToken) : null;

        await File.WriteAllTextAsync(configPath, configContent, cancellationToken);
        _logger.LogInformation("Nginx config written: {Path}", configPath);

        try
        {
            await ReloadNginxAsync(cancellationToken);
        }
        catch
        {
            // Never leave a config behind that fails `nginx -t`: the gateway
            // is shared with other sites, and a broken file would block every
            // later reload (including cert renewals) for all of them.
            if (previous != null) await File.WriteAllTextAsync(configPath, previous, CancellationToken.None);
            else File.Delete(configPath);
            _logger.LogWarning("Reverted nginx config {Path} after failed reload.", configPath);
            throw;
        }
    }

    public async Task RemoveConfigAsync(string subdomain, CancellationToken cancellationToken = default)
    {
        var configPath = ConfigPathFor(subdomain);
        if (!File.Exists(configPath)) return;

        File.Delete(configPath);
        _logger.LogInformation("Nginx config removed: {Path}", configPath);
        await ReloadNginxAsync(cancellationToken);
    }

    public async Task ReloadNginxAsync(CancellationToken cancellationToken = default)
    {
        // Exec into the real gateway container rather than a local nginx copy.
        var gatewayContainer = Environment.GetEnvironmentVariable("GATEWAY_NGINX_CONTAINER") ?? "gateway-nginx";

        try
        {
            var (testCode, testOut) = await RunDockerAsync(["exec", gatewayContainer, "nginx", "-t"], cancellationToken);
            if (testCode != 0)
            {
                _logger.LogError("Nginx syntax test (nginx -t) failed: {Error}", testOut);
                throw new InvalidOperationException($"Nginx syntax test (nginx -t) failed: {testOut.Trim()}");
            }

            var (reloadCode, reloadOut) = await RunDockerAsync(["exec", gatewayContainer, "nginx", "-s", "reload"], cancellationToken);
            if (reloadCode != 0)
            {
                _logger.LogError("Nginx reload failed: {Error}", reloadOut);
                throw new InvalidOperationException($"Nginx reload (nginx -s reload) failed: {reloadOut.Trim()}");
            }

            _logger.LogInformation("Nginx reloaded without downtime.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning("The docker CLI was not found on the system. (nginx -t / nginx -s reload skipped)");
        }
    }

    private static async Task<(int ExitCode, string Output)> RunDockerAsync(string[] args, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = "docker",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start docker CLI.");
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var err = await stderr;
        return (process.ExitCode, string.IsNullOrWhiteSpace(err) ? await stdout : err);
    }
}
