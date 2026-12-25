using System.Globalization;
using MatHosting.Modules;

namespace MatCMS.HostingModule;

/// <summary>
/// MatCMS in MatHosting: a company books a MatCMS Cloud and any number of websites that belong to it, and MatHosting makes containers, addresses and pages from what stands here.
/// </summary>
/// <remarks>
/// <para>The ids, the volumes and the names of the container, the settings, the secrets and the connection stand in the database of MatHosting. They never change.</para>
/// <para>
/// A blueprint counts from <see cref="Blueprint.FromVersion"/> on. When an app learns something that a server has to know, it gets a second blueprint with the same id, and the first
/// one stays for the services that still run the older version.
/// </para>
/// <para>Whether the two apps do what stands here is asked in <c>MatCMS.HostingModule.Tests</c>: it starts both of them with exactly these variables.</para>
/// </remarks>
public sealed class MatCmsModule : IHostingModule
{
    /// <summary>The id of the blueprint of a MatCMS Cloud.</summary>
    public const string Cloud = "cloud";

    /// <summary>The id of the blueprint of a website.</summary>
    public const string Website = "website";

    /// <summary>What a cloud offers and a website needs (<c>CloudPlatform.CmsCloud</c> in MatCMS.Cloud).</summary>
    private const string Capability = "cms.cloud";

    /// <summary>
    /// Without these glibc keeps what an app has used for pictures, and the limit ends a website that shrinks a few photo albums one after the other. Measured on 23 December 2026:
    /// with them 384 MB are enough, without them they never were.
    /// </summary>
    private static readonly Dictionary<string, Value> Memory = new()
    {
        ["MALLOC_ARENA_MAX"] = "2",
        ["MALLOC_MMAP_THRESHOLD_"] = "131072",
        ["MALLOC_TRIM_THRESHOLD_"] = "131072",
    };

    /// <inheritdoc/>
    public ModuleInfo Info { get; } = new()
    {
        Id = "matcms",
        Name = new("MatCMS", "MatCMS"),
        About = new("Websites mit MatCMS, verwaltet in einer eigenen MatCMS Cloud.", "Websites with MatCMS, looked after in a MatCMS Cloud of your own."),
        Icon = "layers",
    };

    /// <inheritdoc/>
    public IReadOnlyList<Blueprint> Blueprints { get; } =
    [
        new()
        {
            Id = Cloud,
            FromVersion = "1.15", // the first one that tells its websites the address from MAT_PUBLIC_URL: before, "sign in with the cloud" led into the Docker network
            Name = new("MatCMS Cloud", "MatCMS Cloud"),
            About = new("Die Steuerzentrale für deine Websites.", "The control centre for your websites."),
            Icon = "cloud",
            Containers =
            [
                new()
                {
                    Name = "web",
                    Image = "ghcr.io/real-ttx/matcms-cloud",
                    Environment = new Dictionary<string, Value>(Memory)
                    {
                        ["MAT_API_KEY"] = Value.Secret("api"),
                        ["MAT_PUBLIC_URL"] = Value.PublicUrl,
                        ["MAT_INTERNAL_URL"] = Value.InternalUrl,
                        ["MATCMSCLOUD_ADMIN_PASSWORD"] = Value.Setting("password"),
                        ["MatCmsCloud__Proxy__TrustAll"] = "true", // from the internet only the proxy of its server reaches the container
                        ["MatCmsCloud__Docker__Endpoint"] = "", // MatHosting makes and updates the websites; without this the cloud reports its Docker as broken
                    },
                    Volumes = [new() { Name = "data", Path = "/app/appdata" }],
                    Temp = ["/tmp"],
                    MemoryMb = 512,
                    Capabilities = ["CHOWN", "SETGID", "SETUID"], // its entry point begins as root and steps down to "app"
                    Health = new() { Port = 8080, Path = "/api/health", StartSeconds = 180 },
                },
            ],
            Settings = [Password("Passwort für die Cloud", "Password for the cloud")],
            Route = new() { Container = "web", Port = 8080 },
            Api = new() { Container = "web", Port = 8080, Provides = [Capability] },
            Links = [new() { Label = new("Cloud öffnen", "Open the cloud"), Path = "/admin" }],
        },
        new()
        {
            Id = Website,
            FromVersion = "1.14", // the first one with a start password: before, every website began with admin/admin, open to the internet
            Name = new("Website", "Website"),
            About = new("Eine Website mit MatCMS.", "A website with MatCMS."),
            Icon = "globe",
            Containers =
            [
                new()
                {
                    Name = "web",
                    Image = "ghcr.io/real-ttx/matcms",
                    Environment = new Dictionary<string, Value>(Memory)
                    {
                        ["MAT_CMS_CLOUD_URL"] = Value.Connection("cloud", "MAT_CMS_CLOUD_URL"),
                        ["MAT_CMS_CLOUD_KEY"] = Value.Connection("cloud", "MAT_CMS_CLOUD_KEY"),
                        ["MAT_CMS_CLOUD_INTERNAL_URL"] = Value.Connection("cloud", "MAT_CMS_CLOUD_INTERNAL_URL"),
                        ["MAT_PUBLIC_URL"] = Value.PublicUrl,
                        ["MATCMS_ADMIN_PASSWORD"] = Value.Setting("password"),
                        ["MATCMS_SITE_NAME"] = Value.ServiceName, // the title of the new website, and what its cloud lists it as
                        ["MatCms__Proxy__TrustAll"] = "true",
                    },
                    Volumes = [new() { Name = "data", Path = "/app/appdata" }],
                    Temp = ["/tmp"],
                    MemoryMb = 384,
                    Health = new() { Port = 8080, Path = "/api/health", StartSeconds = 180 },
                },
            ],
            Settings = [Password("Passwort für das CMS", "Password for the CMS")],
            Connections = [new() { Name = "cloud", Capability = Capability, Label = new("Gehört zu dieser Cloud", "Belongs to this cloud") }],
            Route = new() { Container = "web", Port = 8080 },
            Links = [new() { Label = new("Im CMS anmelden", "Sign in to the CMS"), Path = "/admin" }],
        },
    ];

    /// <summary>A cloud whose profile does not take in new websites by itself has them wait, and nobody would notice from outside.</summary>
    public IReadOnlyList<Note> Notes(ServiceInfo service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return service.Blueprint == Cloud && int.TryParse(service.State.GetValueOrDefault("pending"), NumberStyles.None, CultureInfo.InvariantCulture, out var waiting) && waiting > 0
            ? [new() { Text = new($"Warten auf deine Freigabe: {waiting}", $"Waiting for your approval: {waiting}"), Level = NoteLevel.Warning, Path = "/admin/instances" }]
            : [];
    }

    /// <summary>The password of the first account. The app keeps it itself and reads the variable only while its database is empty.</summary>
    private static Setting Password(string de, string en) => new()
    {
        Name = "password",
        Label = new(de, en),
        Hint = new("Dein Benutzername ist admin.", "Your user name is admin."),
        Kind = SettingKind.Secret,
        Required = true,
        MinLength = 10,
        MaxLength = 100,
        FirstStartOnly = true,
    };
}
