using ContainerForest.Aggregator.Infrastructure.Deployments;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Deployments;

public class YamlComposeOutlinerTests
{
    private readonly YamlComposeOutliner outliner = new();

    [Fact]
    public void Reads_mounts_in_short_and_long_syntax_with_their_lines()
    {
        var outline = outliner.Outline("""
            services:
              web:
                image: nginx
                volumes:
                  - ./conf:/etc/nginx:ro
                  - data:/data
                  - /anonymous
                  - type: bind
                    source: /srv/www
                    target: /www
                    read_only: true
                tmpfs: /tmp
                secrets:
                  - token
                  - source: cert
                    target: tls.pem
                configs:
                  - site
                env_file:
                  - .env
                  - path: extra.env
            """)!;

        var web = Assert.Single(outline.Services);
        Assert.Equal(
            [
                ("bind", "./conf", "/etc/nginx", true, 5), ("volume", "data", "/data", false, 6), ("volume", null, "/anonymous", false, 7),
                ("bind", "/srv/www", "/www", true, 8), ("tmpfs", null, "/tmp", false, 12), ("secret", "token", "/run/secrets/token", true, 14),
                ("secret", "cert", "/run/secrets/tls.pem", true, 15), ("config", "site", "/site", true, 18),
            ],
            web.Mounts.Select(m => (m.Type, m.Source, m.Target, m.ReadOnly, m.Line)));
        Assert.Equal([("env_file", ".env", 20), ("env_file", "extra.env", 21)], web.Files.Select(f => (f.Kind, f.Path, f.Line)));
    }

    [Fact]
    public void Reads_host_names_from_caddy_and_traefik_labels()
    {
        var outline = outliner.Outline("""
            services:
              web:
                image: nginx
                labels:
                  caddy: "https://a.example.com, b.example.com:8443"
                  caddy_1: ":80"
                  caddy.reverse_proxy: "{{upstreams 80}}"
              api:
                image: api
                labels:
                  - traefik.http.routers.api.rule=Host(`api.example.com`) || Host(`x.example.com`)
            """)!;

        Assert.Equal([("a.example.com", 5), ("b.example.com", 5)], outline.Services[0].Hosts.Select(h => (h.Host, h.Line)));
        Assert.Equal(["api.example.com", "x.example.com"], outline.Services[1].Hosts.Select(h => h.Host));
    }

    [Fact]
    public void Fingerprint_ignores_formatting_and_key_order_but_not_values()
    {
        var a = outliner.Outline("services:\n  web:\n    image: nginx\n    restart: always\n")!.Services[0];
        var b = outliner.Outline("services:\n  web: {restart: always, image: \"nginx\"}\n")!.Services[0];
        var c = outliner.Outline("services:\n  web:\n    image: nginx:2\n    restart: always\n")!.Services[0];

        Assert.Equal(a.Fingerprint, b.Fingerprint);
        Assert.NotEqual(a.Fingerprint, c.Fingerprint);
    }

    [Fact]
    public void Top_level_sections_and_what_merges_into_services_are_reported()
    {
        var outline = outliner.Outline("""
            x-defaults: &defaults
              restart: always
            services:
              web:
                <<: *defaults
                image: nginx
                healthcheck:
                  test: ["CMD", "true"]
                ports:
                  - "8080:80"
                  - target: 443
                    published: 8443
                    protocol: udp
            volumes:
              data: {}
            networks:
              caddy:
                external: true
              internal: {}
            secrets:
              token:
                file: ./secrets/token
            """)!;

        var web = outline.Services[0];
        Assert.True(outline.Merged);
        Assert.Equal(("always", true), (web.Restart, web.HasHealthcheck));
        Assert.Equal(["8080:80", "8443:443/udp"], web.Ports);
        Assert.Equal(["data"], outline.Volumes);
        Assert.Equal([("caddy", true), ("internal", false)], outline.Networks.Select(n => (n.Name, n.External)));
        Assert.Equal("./secrets/token", outline.Secrets["token"]);
    }

    [Fact]
    public void Not_a_mapping_is_null()
    {
        Assert.Null(outliner.Outline("- a\n- b\n"));
        Assert.Null(outliner.Outline("services: [\n"));
    }
}
