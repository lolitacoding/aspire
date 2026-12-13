namespace Lolitacoding.Aspire.RocketMQ.IntegrationTests;

/// <summary>
/// Detects whether a container runtime that Aspire can use (Docker or Podman) is reachable. The integration tests
/// skip themselves instead of failing when no runtime is installed.
/// </summary>
/// <remarks>
/// The check looks at the well-known endpoints rather than shelling out to a CLI, so it stays fast and does not
/// depend on the tools being on the <c>PATH</c>. Set <c>ROCKETMQ_TESTS_ASSUME_CONTAINER_RUNTIME=1</c> to bypass it
/// when the runtime listens somewhere else.
/// </remarks>
internal static class ContainerRuntime
{
    internal static bool IsAvailable()
    {
        if (Environment.GetEnvironmentVariable("ROCKETMQ_TESTS_ASSUME_CONTAINER_RUNTIME") is "1" or "true" or "True")
        {
            return true;
        }

        // Lets the skip path be exercised on a machine that does have a runtime (for example in the CI of this repo).
        if (Environment.GetEnvironmentVariable("ROCKETMQ_TESTS_DISABLE_CONTAINER_RUNTIME") is "1" or "true" or "True")
        {
            return false;
        }

        // An explicit DOCKER_HOST (tcp://, npipe:// or unix://) means the caller configured the runtime itself.
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            // Docker Desktop creates the Linux engine pipe; Podman desktop creates its own.
            return File.Exists(@"\\.\pipe\docker_engine")
                || File.Exists(@"\\.\pipe\dockerDesktopLinuxEngine")
                || File.Exists(@"\\.\pipe\podman.sock");
        }

        var runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");

        return File.Exists("/var/run/docker.sock")
            || File.Exists("/run/docker.sock")
            || File.Exists("/run/podman/podman.sock")
            || (!string.IsNullOrEmpty(runtimeDirectory)
                && File.Exists(Path.Combine(runtimeDirectory, "podman", "podman.sock")));
    }
}
