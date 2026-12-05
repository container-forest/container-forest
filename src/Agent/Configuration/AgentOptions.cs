namespace ContainerForest.Agent.Configuration;

/// <summary>Configuration section "Agent" (env: CF_AGENT__...).</summary>
public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    /// <summary>The aggregator's gRPC endpoint, e.g. https://forest.example.com or http://localhost:5081.</summary>
    public Uri? ControllerUrl { get; set; }

    /// <summary>One-time token; needed only while the agent has no saved credentials.</summary>
    public string? EnrollmentToken { get; set; }

    /// <summary>Directory for the agent's own data, including its credentials.</summary>
    public string DataDirectory { get; set; } = DefaultDataDirectory();

    /// <summary>
    /// Parent of the stack directories (&lt;StacksDirectory&gt;/&lt;stack&gt;); "stacks" in <see cref="DataDirectory"/> when not set.
    /// It must be mounted into the agent's container at the same path as on the host: the Docker daemon resolves
    /// bind mounts of the stacks by host paths.
    /// </summary>
    public string? StacksDirectory { get; set; }

    /// <summary>
    /// Host tmpfs for secret files, so their content never reaches a disk. Not used on Windows (development only),
    /// where secret files are written into the stack directory.
    /// </summary>
    public string SecretsDirectory { get; set; } = "/run/container-forest";

    /// <summary>
    /// The host's root directory mounted read-only into the agent's container (deploy/agent/compose.yaml: /:/host:ro,rslave),
    /// so the agent can check bind-mount sources anywhere on the host for symbolic links (ADR-0012). Null when not
    /// mounted: then only paths in the agent's own directories, which are mounted at the same path, can be checked.
    /// </summary>
    public string? HostRoot { get; set; }

    /// <summary>
    /// Directories with compose projects the host's administrator runs by hand, e.g. /srv/docker: the panel can then
    /// pull, up, restart and take them down as unmanaged stacks (ADR-0016). Each must be mounted into the agent's
    /// container at the same path as on the host, read-only is enough, because compose resolves the projects' relative
    /// paths there. Empty (the default) turns unmanaged stacks off. They must not overlap the agent's own directories.
    /// </summary>
    public List<string> UnmanagedStackRoots { get; set; } = [];

    /// <summary>The docker CLI with the compose plugin; a name is looked up in PATH.</summary>
    public string DockerExecutable { get; set; } = "docker";

    /// <summary>How long one docker compose run may take. The aggregator waits up to 15 minutes for a deployment.</summary>
    public TimeSpan ComposeTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>The aggregator drops a connection that is silent for 45 s.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How often the agent sends resource usage (ADR-0017); zero turns metrics off. Container counters come from the
    /// host's cgroup files under <see cref="HostRoot"/>, or from Docker's stats API where those cannot be read.
    /// </summary>
    public TimeSpan MetricsInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How often the agent asks Docker for its disk usage (docker system df), which is slow on big hosts.</summary>
    public TimeSpan DiskUsageInterval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Terminals in containers (ADR-0022).</summary>
    public ExecOptions Exec { get; set; } = new();

    /// <summary>How the agent reaches the aggregator: quick connections and a proxy.</summary>
    public ConnectionOptions Connection { get; set; } = new();

    /// <summary>
    /// Lines a second one log follow sends beyond its tail (ADR-0022); the rest are counted as dropped, so a noisy
    /// container can't take the stream from heartbeats and other commands.
    /// </summary>
    public int LogFollowLinesPerSecond { get; set; } = 1000;

    public string StacksRoot => StacksDirectory ?? Path.Combine(DataDirectory, "stacks");

    public static string DefaultDataDirectory() =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "container-forest")
            : "/opt/container-forest";

    /// <summary>The unmanaged stack roots as full paths without a trailing separator.</summary>
    public IReadOnlyList<string> NormalizedUnmanagedStackRoots =>
        UnmanagedStackRoots.Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))).Distinct().ToList();

    // An absolute path that neither contains nor lies in a directory the agent writes itself: a stack the agent
    // deploys must never be taken for an unmanaged one, and the agent's credentials must stay out of compose's reach.
    private bool IsValidUnmanagedRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
        {
            return false;
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string[] own = [DataDirectory, StacksRoot, SecretsDirectory];
        return own.Where(d => Path.IsPathFullyQualified(d))
            .Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d)))
            .All(d => !PathContains(full, d) && !PathContains(d, full));
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="directory"/> or lies in it, compared by whole segments.</summary>
    public static bool PathContains(string directory, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var root = Path.TrimEndingDirectorySeparator(directory);
        return path.Equals(root, comparison)
            || path.StartsWith(root + Path.DirectorySeparatorChar, comparison)
            || (root.EndsWith(Path.DirectorySeparatorChar) && path.StartsWith(root, comparison));
    }

    public bool IsValid() =>
        ControllerUrl is { IsAbsoluteUri: true } url
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrWhiteSpace(DataDirectory)
        && Path.IsPathFullyQualified(StacksRoot)
        && (OperatingSystem.IsWindows() || Path.IsPathFullyQualified(SecretsDirectory))
        && (HostRoot is null || Path.IsPathFullyQualified(HostRoot))
        && UnmanagedStackRoots.All(IsValidUnmanagedRoot)
        && !string.IsNullOrWhiteSpace(DockerExecutable)
        && ComposeTimeout > TimeSpan.Zero
        && HeartbeatInterval > TimeSpan.Zero
        && (MetricsInterval == TimeSpan.Zero || MetricsInterval >= TimeSpan.FromSeconds(1))
        && DiskUsageInterval >= TimeSpan.FromMinutes(1)
        && LogFollowLinesPerSecond >= 1
        && Connection.IsValid(ControllerUrl);
}

/// <summary>Section "Agent:Connection" (env: CF_AGENT__CONNECTION__...).</summary>
public sealed class ConnectionOptions
{
    /// <summary>The shortest <see cref="SessionLifetime"/>: each session costs a Hello and a database write on the aggregator.</summary>
    public static readonly TimeSpan MinSessionLifetime = TimeSpan.FromSeconds(10);

    /// <summary>The smallest <see cref="SessionBytes"/>: a TLS handshake alone takes about 5 KB of it.</summary>
    public const int MinSessionBytes = 8192;

    private static readonly string[] ProxySchemes = ["http", "https", "socks4", "socks4a", "socks5"];

    /// <summary>
    /// Quick connections, for networks that stall long-lived TCP connections; zero (the default) turns them off. Each
    /// Connect session then has its own TCP connection and lasts about this long: the agent opens the next session first
    /// and then retires the old one, once no command or terminal runs on it (a running deployment holds it). A session
    /// that breaks anyway is retried within about a second instead of with the usual backoff. At least 10 s.
    /// </summary>
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// Capped connections (ADR-0023), for networks that freeze a TCP connection once a few KB have gone through it; zero
    /// (the default) turns them off. The agent counts every byte on the wire, TLS included, and moves to a new session
    /// on a fresh connection before one has carried this many in both directions together. Commands, results and
    /// output carry on over the sessions; messages larger than 2 KB travel in pieces. Needs an aggregator that knows
    /// capped connections. Set it well below the network's limit, e.g. 12000 for a 16 KB one. At least 8192. Works
    /// with <see cref="SessionLifetime"/> too: a session then ends at whichever comes first.
    /// </summary>
    public int SessionBytes { get; set; }

    /// <summary>
    /// Proxy for every call to the aggregator: http://, https://, socks4://, socks4a:// or socks5://host:port, with an
    /// optional percent-encoded user:password@. Not set: the system proxy (HTTPS_PROXY and the like) applies, as before.
    /// An HTTP(S) proxy needs an https:// controller URL: it tunnels TLS with CONNECT but can't forward cleartext gRPC (h2c).
    /// </summary>
    public Uri? Proxy { get; set; }

    public bool QuickConnections => SessionLifetime > TimeSpan.Zero || CappedConnections;

    public bool CappedConnections => SessionBytes > 0;

    public bool IsValid(Uri? controllerUrl) =>
        (SessionLifetime == TimeSpan.Zero || SessionLifetime >= MinSessionLifetime)
        && (SessionBytes == 0 || SessionBytes >= MinSessionBytes)
        && (Proxy is null || IsValidProxy(Proxy, controllerUrl));

    private static bool IsValidProxy(Uri proxy, Uri? controllerUrl) =>
        proxy.IsAbsoluteUri
        && ProxySchemes.Contains(proxy.Scheme)
        && !string.IsNullOrEmpty(proxy.Host)
        && proxy.Port > 0
        && proxy.AbsolutePath == "/"
        && string.IsNullOrEmpty(proxy.Query)
        && (proxy.Scheme.StartsWith("socks", StringComparison.Ordinal) || controllerUrl?.Scheme == Uri.UriSchemeHttps);
}

/// <summary>Section "Agent:Exec" (env: CF_AGENT__EXEC__...).</summary>
public sealed class ExecOptions
{
    /// <summary>
    /// Allows exec in this host's containers (ADR-0022): the only command with a user's argument vector, run inside a
    /// container through Docker's exec API, never privileged. Off on a host where an Editor must not get a shell in
    /// containers; the panel then hides the terminal.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
