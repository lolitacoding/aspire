# Changelog

## Nacos 17.0.1.2

- Require the stable Nacos SDK 0.3.0 or later and reference its core package directly. The SDK's
  DI extensions retain their namespace but now live in the core assembly. Remove any application
  reference to the retired standalone DI package and rebuild consumers.
- Preserve the SDK's module activation on first use. Applications that need startup connections
  can select them with `AddNacosHostedService(NacosModules.Config | NacosModules.Naming)`.
- Migrate configuration bootstrap settings to `NacosConfigurationSourceOptions.Client`. The
  sample uses the published gRPC port offset and supports independently allocated HTTP and gRPC
  ports. A real-container test verifies initial configuration loading and hot reload.
- Pin the Nacos server image to 3.2.4 and check the readiness response body as well as its HTTP
  status before dependent resources start.

## RocketMQ 17.0.1.1

- Coordinate client creation, release and host shutdown so clients created during shutdown are
  disposed. Add `IRocketMQClientFactory.ReleaseClientAsync` to release short-lived clients and
  remove them from factory tracking. The sample reuses its producer for the host lifetime.
- Check Broker registration through the NameServer and observe the Broker container's running
  state. Keep the Proxy HTTP/2 readiness check.
- Pin the Dashboard image by its verified multi-platform digest. The persistence test now
  verifies the consumer offset and an exact pending message after a full restart.

## Dependency and release policy

Both releases express SDK dependencies as inclusive minimum versions without upper bounds.
The tested minimums are Aspire 17.0.1, Nacos SDK 0.3.0 and RocketMQ.Client 5.2.1. NuGet's ordinary
version notation already represented a minimum; the central versions now make this policy
explicit. CI also validates the generated NuGet dependency ranges and requires the Nacos and
RocketMQ container suites to run before publishing. Future breaking SDK releases may require
further adaptation even though the dependency ranges permit newer versions.
