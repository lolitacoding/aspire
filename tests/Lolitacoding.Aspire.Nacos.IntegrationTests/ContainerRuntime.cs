namespace Lolitacoding.Aspire.Nacos.IntegrationTests;

internal static class ContainerRuntime
{
    internal static bool IsAvailable()
    {
        if (Environment.GetEnvironmentVariable("NACOS_TESTS_ASSUME_CONTAINER_RUNTIME") is "1" or "true" or "True")
        {
            return true;
        }

        if (Environment.GetEnvironmentVariable("NACOS_TESTS_DISABLE_CONTAINER_RUNTIME") is "1" or "true" or "True")
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            return File.Exists(@"\\.\pipe\docker_engine")
                || File.Exists(@"\\.\pipe\dockerDesktopLinuxEngine")
                || File.Exists(@"\\.\pipe\podman.sock");
        }

        string? runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return File.Exists("/var/run/docker.sock")
            || File.Exists("/run/docker.sock")
            || File.Exists("/run/podman/podman.sock")
            || (!string.IsNullOrEmpty(runtimeDirectory)
                && File.Exists(Path.Combine(runtimeDirectory, "podman", "podman.sock")));
    }
}
