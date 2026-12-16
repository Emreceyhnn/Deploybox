using DeployBox.Orchestrator.Models;
using DeployBox.Orchestrator.Services;

namespace DeployBox.Orchestrator.Tests;

public class PayloadValidatorTests
{
    private static DeploymentPayload Valid() => new()
    {
        DeploymentId = Guid.NewGuid().ToString(),
        ProjectId = Guid.NewGuid().ToString(),
        RepoFullName = "octocat/hello-world",
        Branch = "main",
        Subdomain = "my-app",
        ContainerPort = 3000,
        ImageTag = "latest",
        TriggerType = "push",
    };

    [Fact]
    public void Accepts_a_normal_job() => Assert.Null(PayloadValidator.Validate(Valid()));

    [Theory]
    [InlineData("deploybox")]        // would overwrite the platform's own vhost
    [InlineData("client")]           // infra container name
    [InlineData("randevum")]         // another app on the same gateway
    [InlineData("deploybox-staging")]
    [InlineData("x.y")]
    [InlineData("a; location / { alias /etc/nginx/certs/; }")]
    [InlineData("ok\nserver_name evil.com")]
    [InlineData("../../etc/passwd")]
    [InlineData("-ab")]
    public void Rejects_dangerous_or_reserved_subdomains(string subdomain)
    {
        var p = Valid();
        p.Subdomain = subdomain;
        Assert.NotNull(PayloadValidator.Validate(p));
    }

    [Theory]
    [InlineData("/etc")]
    [InlineData("https://evil.example/repo.git")]
    [InlineData("owner/../x")]
    [InlineData("owner")]
    public void Rejects_non_github_repo_references(string repo)
    {
        var p = Valid();
        p.RepoFullName = repo;
        Assert.NotNull(PayloadValidator.Validate(p));
    }

    [Theory]
    [InlineData("alpine:latest")]
    [InlineData("deploybox/other-app:abc1234")]
    [InlineData("deploybox/my-app:abc;rm")]
    public void Rejects_images_not_built_for_this_project(string image)
    {
        var p = Valid();
        p.ImageTag = image;
        Assert.NotNull(PayloadValidator.Validate(p));
    }

    [Fact]
    public void Accepts_own_image_for_rollback()
    {
        var p = Valid();
        p.TriggerType = "rollback";
        p.ImageTag = "deploybox/my-app:abc1234";
        Assert.Null(PayloadValidator.Validate(p));
    }

    [Fact]
    public void Teardown_only_needs_ids_and_subdomain()
    {
        var p = new DeploymentPayload
        {
            DeploymentId = Guid.NewGuid().ToString(),
            ProjectId = Guid.NewGuid().ToString(),
            Subdomain = "my-app",
            TriggerType = "teardown",
        };
        Assert.Null(PayloadValidator.Validate(p));
    }

    [Fact]
    public void Rejects_non_guid_ids()
    {
        var p = Valid();
        p.DeploymentId = "../x";
        Assert.NotNull(PayloadValidator.Validate(p));
    }
}
