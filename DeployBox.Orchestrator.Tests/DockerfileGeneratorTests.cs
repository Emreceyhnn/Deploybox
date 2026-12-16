using DeployBox.Orchestrator.Services;

namespace DeployBox.Orchestrator.Tests;

public class DockerfileGeneratorTests
{
    [Fact]
    public void Static_site_dockerfile_rewrites_nginx_listen_port_with_working_regex()
    {
        var dir = Directory.CreateTempSubdirectory("dbx-gen-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "index.html"), "<h1>hi</h1>");
            Assert.True(new DockerfileGeneratorService().EnsureDockerfile(dir, 8080));

            var df = File.ReadAllText(Path.Combine(dir, "Dockerfile"));
            // Regression: the old `listen\\s*80;` never matched, so nginx kept
            // listening on 80 while the image claimed 8080.
            Assert.DoesNotContain(@"\\s", df);
            Assert.Contains("listen[[:space:]]+80;", df);
            Assert.Contains("listen 8080;", df);
            Assert.Contains("EXPOSE 8080", df);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Existing_dockerfile_is_never_overwritten()
    {
        var dir = Directory.CreateTempSubdirectory("dbx-gen-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "Dockerfile"), "FROM scratch");
            Assert.False(new DockerfileGeneratorService().EnsureDockerfile(dir, 3000));
            Assert.Equal("FROM scratch", File.ReadAllText(Path.Combine(dir, "Dockerfile")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
