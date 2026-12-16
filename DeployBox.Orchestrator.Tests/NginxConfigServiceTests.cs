using DeployBox.Orchestrator.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeployBox.Orchestrator.Tests;

public class NginxConfigServiceTests
{
    private static readonly string TemplatePath = Path.Combine(AppContext.BaseDirectory, "Templates", "nginx-site.conf.template");

    private static NginxConfigService Create(string appDomain = "example.test") =>
        new(NullLogger<NginxConfigService>.Instance, TemplatePath, Path.GetTempPath(), appDomain);

    [Fact]
    public async Task Renders_subdomain_domain_ip_and_port()
    {
        var conf = await Create().GenerateConfigAsync("my-app", "172.20.0.5", 8080);

        Assert.Contains("server_name my-app.example.test;", conf);
        Assert.Contains("proxy_pass http://172.20.0.5:8080;", conf);
        Assert.DoesNotContain("{{", conf);
    }

    [Theory]
    [InlineData("deploybox", "172.20.0.5", 80)]
    [InlineData("a;b", "172.20.0.5", 80)]
    [InlineData("my-app", "172.20.0.5; include /etc/passwd", 80)]
    [InlineData("my-app", "172.20.0.5", 0)]
    public async Task Refuses_values_that_could_inject_nginx_directives(string sub, string ip, int port)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Create().GenerateConfigAsync(sub, ip, port));
    }

    [Fact]
    public void Tenant_files_are_namespaced() => Assert.Equal("dbx-", NginxConfigService.ConfigFilePrefix);

    [Fact]
    public void Tenant_containers_never_collide_with_platform_containers()
    {
        // "client" is reserved anyway, but even an allowed name gets a
        // prefix that platform containers (deploybox-client, ...) don't use.
        Assert.Equal("deploybox-app-cli", DeploymentProcessor.ContainerNameFor("cli"));
    }
}
