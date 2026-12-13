using System.Globalization;
using System.Text;
using ContainerForest.Contracts.Agent;
using Docker.DotNet.Models;
using DockerPortBinding = Docker.DotNet.Models.PortBinding;
using NetworkAttachment = ContainerForest.Contracts.Agent.NetworkAttachment;
using PortBinding = ContainerForest.Contracts.Agent.PortBinding;

namespace ContainerForest.Agent.Docker;

/// <summary>Turns docker inspect into <see cref="ContainerDetails"/>, leaving out the values of environment variables.</summary>
public static class ContainerDetailsMapper
{
    /// <summary>The longest health check output sent, in UTF-8 bytes; a check can print a lot.</summary>
    public const int MaxHealthOutputBytes = 2048;

    public static ContainerDetails ToDetails(ContainerInspectResponse inspect)
    {
        var config = inspect.Config;
        var state = inspect.State;
        var details = new ContainerDetails
        {
            Id = inspect.ID ?? "",
            Image = config?.Image ?? "",
            ImageId = inspect.Image ?? "",
            WorkingDir = config?.WorkingDir ?? "",
            User = config?.User ?? "",
            Hostname = config?.Hostname ?? "",
            RestartPolicy = RestartPolicyName(inspect.HostConfig?.RestartPolicy?.Name),
            RestartMaxRetries = (int)Math.Clamp(inspect.HostConfig?.RestartPolicy?.MaximumRetryCount ?? 0, 0, int.MaxValue),
            RestartCount = (int)Math.Clamp(inspect.RestartCount, 0, int.MaxValue),
            StartedUnixMs = UnixMs(state?.StartedAt),
            FinishedUnixMs = UnixMs(state?.FinishedAt),
            ExitCode = (int)(state?.ExitCode ?? 0),
        };
        details.Entrypoint.AddRange(config?.Entrypoint ?? []);
        details.Command.AddRange(config?.Cmd ?? []);
        details.Ports.AddRange(Ports(inspect.NetworkSettings?.Ports, config?.ExposedPorts?.Keys));
        details.Mounts.AddRange((inspect.Mounts ?? []).Select(m => new ContainerMount
        {
            Type = m.Type ?? "",
            Source = m.Type == "volume" ? "" : m.Source ?? "",
            Name = m.Name ?? "",
            Destination = m.Destination ?? "",
            ReadOnly = !m.RW,
        }).OrderBy(m => m.Destination, StringComparer.Ordinal));
        foreach (var (key, value) in config?.Labels ?? new Dictionary<string, string>())
        {
            details.Labels[key] = value ?? "";
        }

        // NAME=value or a bare NAME; only the name is kept.
        details.EnvNames.AddRange((config?.Env ?? [])
            .Select(e => e.Split('=', 2)[0])
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal));
        details.Networks.AddRange((inspect.NetworkSettings?.Networks ?? new Dictionary<string, EndpointSettings>())
            .OrderBy(n => n.Key, StringComparer.Ordinal)
            .Select(n =>
            {
                var attachment = new NetworkAttachment { Name = n.Key, IpAddress = n.Value?.IPAddress ?? "" };
                attachment.Aliases.AddRange((n.Value?.Aliases ?? []).Concat(n.Value?.DNSNames ?? []).Distinct(StringComparer.Ordinal));
                return attachment;
            }));
        if (config?.Healthcheck?.Test is { Count: > 0 } test && test[0] != "NONE")
        {
            var health = new ContainerHealth
            {
                Status = state?.Health?.Status ?? "",
                FailingStreak = (int)Math.Clamp(state?.Health?.FailingStreak ?? 0, 0, int.MaxValue),
            };
            health.Test.AddRange(test);
            if (state?.Health?.Log?.LastOrDefault() is { } last)
            {
                health.LastCheckUnixMs = UnixMs(last.End == default ? last.Start : last.End);
                health.LastExitCode = (int)last.ExitCode;
                health.LastOutput = Cut(last.Output ?? "", MaxHealthOutputBytes);
            }

            details.Health = health;
        }

        return details;
    }

    private static IEnumerable<PortBinding> Ports(
        IDictionary<string, IList<DockerPortBinding>>? published, IEnumerable<string>? exposed)
    {
        var keys = (published?.Keys ?? []).Concat(exposed ?? []).Distinct(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            // "80/tcp"
            var parts = key.Split('/', 2);
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            {
                continue;
            }

            var protocol = parts.Length > 1 ? parts[1] : "tcp";
            var bindings = published is not null && published.TryGetValue(key, out var list) && list is { Count: > 0 } ? list : null;
            if (bindings is null)
            {
                yield return new PortBinding { ContainerPort = port, Protocol = protocol };
                continue;
            }

            foreach (var binding in bindings)
            {
                yield return new PortBinding
                {
                    ContainerPort = port, Protocol = protocol, HostIp = binding.HostIP ?? "", HostPort = binding.HostPort ?? "",
                };
            }
        }
    }

    // Docker's names: "no", "always", "unless-stopped", "on-failure"; an unset policy is "no".
    private static string RestartPolicyName(RestartPolicyKind? kind) => kind switch
    {
        null or RestartPolicyKind.Undefined or RestartPolicyKind.No => "no",
        RestartPolicyKind.Always => "always",
        RestartPolicyKind.UnlessStopped => "unless-stopped",
        RestartPolicyKind.OnFailure => "on-failure",
        _ => kind.Value.ToString().ToLowerInvariant(),
    };

    // Docker writes "0001-01-01T00:00:00Z" for a time that never happened.
    private static long UnixMs(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year > 1
            ? at.ToUnixTimeMilliseconds()
            : 0;

    private static long UnixMs(DateTime value) =>
        value.Year > 1 ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : 0;

    private static string Cut(string text, int maxBytes)
    {
        text = text.TrimEnd();
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var end = Math.Min(text.Length, maxBytes);
        while (end > 0 && Encoding.UTF8.GetByteCount(text.AsSpan(0, end)) > maxBytes - 3)
        {
            end--;
        }

        if (end > 0 && char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }

        return text[..end] + "…";
    }
}
