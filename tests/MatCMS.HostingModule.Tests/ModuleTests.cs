using MatHosting.Modules;
using Xunit;

namespace MatCMS.HostingModule.Tests;

/// <summary>What the module says, looked at without starting anything.</summary>
public sealed class ModuleTests
{
    private static readonly MatCmsModule Module = new();

    /// <summary>The same rules stop MatHosting at its start. Better to find it here.</summary>
    [Fact]
    public void It_keeps_the_rules_of_MatHosting() => Assert.Empty(ModuleRules.Problems(Module));

    /// <summary>These names stand in the database of MatHosting and in the names of the volumes: changed, the services that are there would lose their data or could not be built any more.</summary>
    [Fact]
    public void What_stands_in_the_database_of_MatHosting_stays_as_it_is()
    {
        Assert.Equal("matcms", Module.Info.Id);
        Assert.Equal(["cloud", "website"], Module.Blueprints.Select(x => x.Id).Distinct());
        Assert.All(Module.Blueprints, blueprint =>
        {
            var container = Assert.Single(blueprint.Containers);
            Assert.Equal(("web", "data", "/app/appdata"), (container.Name, Assert.Single(container.Volumes).Name, container.Volumes[0].Path));
            Assert.Equal("password", Assert.Single(blueprint.Settings).Name);
        });
        Assert.Equal("ghcr.io/real-ttx/matcms-cloud", Blueprints.Newest(MatCmsModule.Cloud).Containers[0].Image);
        Assert.Equal("ghcr.io/real-ttx/matcms", Blueprints.Newest(MatCmsModule.Website).Containers[0].Image);
        Assert.Equal("api", Assert.IsType<SecretValue>(Blueprints.Newest(MatCmsModule.Cloud).Containers[0].Environment["MAT_API_KEY"]).Name);
        Assert.Equal(("cloud", "cms.cloud"), (Blueprints.Newest(MatCmsModule.Website).Connections[0].Name, Blueprints.Newest(MatCmsModule.Website).Connections[0].Capability));
        Assert.Equal(["cms.cloud"], Blueprints.Newest(MatCmsModule.Cloud).Api!.Provides);
    }

    /// <summary>A version that is not released yet cannot be booked, and nobody would find out why.</summary>
    [Theory]
    [InlineData(MatCmsModule.Cloud, "MatCMS.Cloud")]
    [InlineData(MatCmsModule.Website, "MatCMS")]
    public void The_app_in_this_repository_is_new_enough_for_the_newest_blueprint(string blueprint, string project)
    {
        var app = Version.Parse(File.ReadAllText(Path.Combine(RunningApp.Repository, "src", project, "VERSION")).Trim());
        Assert.True(Version.Parse(Blueprints.Newest(blueprint).FromVersion!) <= app, $"{project} is {app}");
    }

    [Theory]
    [InlineData("cloud", "2", "Waiting for your approval: 2")]
    [InlineData("cloud", "0", null)]
    [InlineData("cloud", "many", null)]
    [InlineData("cloud", null, null)]
    [InlineData("website", "2", null)]
    public void Somebody_hears_of_websites_that_wait(string blueprint, string? pending, string? expected)
    {
        var notes = Module.Notes(new ServiceInfo
        {
            Id = Guid.NewGuid(), Blueprint = blueprint, Name = "Meine Cloud", Version = "1.15.1",
            State = pending is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["pending"] = pending },
        });
        Assert.Equal(expected, notes.SingleOrDefault()?.Text.En);
        Assert.All(notes, note => Assert.Equal((NoteLevel.Warning, "/admin/instances"), (note.Level, note.Path)));
    }
}

internal static class Blueprints
{
    /// <summary>The one that counts for the app as it is in this repository.</summary>
    public static Blueprint Newest(string id) => new MatCmsModule().Blueprints.Where(x => x.Id == id).MaxBy(x => Version.Parse(x.FromVersion ?? "0.0"))!;
}
