using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MatHosting.Modules;

namespace MatCMS.HostingModule.Tests;

/// <summary>What MatHosting and the server of a company fill in for a <see cref="Value"/>.</summary>
/// <param name="ServiceName">The name that the company has given the service.</param>
/// <param name="PublicUrl">Its address in the internet. Nobody can open it here.</param>
/// <param name="Settings">What was filled in, by the name of the setting.</param>
/// <param name="Secrets">What MatHosting made, by the name of the secret.</param>
/// <param name="Connections">What the other service has answered, by the name of the variable.</param>
internal sealed record Given(
    string ServiceName, string PublicUrl, IReadOnlyDictionary<string, string> Settings, IReadOnlyDictionary<string, string> Secrets, IReadOnlyDictionary<string, string> Connections);

/// <summary>
/// One of the two apps, started as the program it is, with the variables of its blueprint and nothing else, in an empty folder. What only a container has is missing: its limits, its
/// files that cannot be changed, its entry point.
/// </summary>
internal sealed partial class RunningApp : IAsyncDisposable
{
    private readonly ConcurrentQueue<string> _log = new();
    private readonly Process _process;
    private bool _ended;

    /// <summary>The folder of this repository.</summary>
    public static string Repository { get; } = FindRepository();

    /// <summary>Where it answers on this computer.</summary>
    public string Address { get; }

    /// <summary>A browser: keeps cookies, follows nothing by itself.</summary>
    public HttpClient Browser { get; }

    private RunningApp(Process process, string address)
    {
        (_process, Address) = (process, address);
        Browser = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <param name="project">The folder below <c>src</c>, which is also the name of the program.</param>
    /// <param name="folder">Its data. The second start in the same folder finds what the first has left.</param>
    /// <param name="blueprint">What stands in the module.</param>
    /// <param name="given">The values behind it.</param>
    /// <param name="first">It has never run: only then it gets what is asked for once.</param>
    public static async Task<RunningApp> StartAsync(string project, string folder, Blueprint blueprint, Given given, bool first = true)
    {
        var address = $"http://127.0.0.1:{FreePort()}";
        var container = blueprint.Containers.Single();
        var source = Path.Combine(Repository, "src", project);
        Directory.CreateDirectory(Path.Combine(folder, "wwwroot"));
        Directory.CreateDirectory(Path.Combine(folder, "Resources"));
        foreach (var file in Directory.GetFiles(Path.Combine(source, "Resources"), "*.json").Append(Path.Combine(source, "appsettings.json")).Where(File.Exists))
        {
            File.Copy(file, Path.Combine(folder, Path.GetRelativePath(source, file)), overwrite: true);
        }

        var program = Path.Combine(source, "bin", Configuration, "net10.0", project + ".dll");
        Assert(File.Exists(program), $"{program} was not built");
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(program);
        foreach (var name in start.Environment.Keys.Where(x => x.StartsWith("MAT", StringComparison.OrdinalIgnoreCase) || x.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_URLS"] = address;
        foreach (var (name, value) in container.Environment)
        {
            var once = value is SettingValue setting && blueprint.Settings.Single(x => x.Name == setting.Name).FirstStartOnly;
            if (first || !once)
            {
                start.Environment[name] = Text(value, given, address);
            }
        }

        var process = new Process { StartInfo = start };
        var app = new RunningApp(process, address);
        process.OutputDataReceived += app.Heard;
        process.ErrorDataReceived += app.Heard;
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            // the server of a company asks the same way: whatever is 2xx or 3xx is a yes
            await app.UntilAsync("it is healthy", async () => (int)(await app.Browser.GetAsync(container.Health!.Path)).StatusCode is >= 200 and < 400);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    /// <summary>The page, and an error when it is not one.</summary>
    public async Task<string> PageAsync(string path)
    {
        var answer = await Browser.GetAsync(path);
        Assert(answer.StatusCode == HttpStatusCode.OK, $"{path}: {(int)answer.StatusCode} {answer.Headers.Location}\n{Log}");
        return WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync());
    }

    /// <summary>Fills in the sign-in form as a person would.</summary>
    /// <returns>Whether it let them in.</returns>
    public async Task<bool> SignInAsync(string name, string password)
    {
        var token = Token().Match(await Browser.GetStringAsync("/login")).Groups[1].Value;
        var answer = await Browser.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = name, ["Password"] = password, ["__RequestVerificationToken"] = token }));
        return answer.StatusCode == HttpStatusCode.Redirect;
    }

    /// <summary>A request as MatHosting sends it, with the key of the app.</summary>
    public async Task<string> AskAsync(HttpMethod method, string path, string key, HttpContent? body = null)
    {
        using var client = new HttpClient { BaseAddress = new Uri(Address) };
        using var request = new HttpRequestMessage(method, path) { Content = body, Headers = { { "X-Api-Key", key } } };
        var answer = await client.SendAsync(request);
        var text = await answer.Content.ReadAsStringAsync();
        Assert(answer.IsSuccessStatusCode, $"{method} {path}: {(int)answer.StatusCode} {text}\n{Log}");
        return text;
    }

    /// <summary>Asks again and again until it is so.</summary>
    public async Task UntilAsync(string what, Func<Task<bool>> check)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (await check())
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // not listening yet
            }

            Assert(!_process.HasExited, $"The app has ended with {(_process.HasExited ? _process.ExitCode : 0)} before {what}.\n{Log}");
            Assert(watch.Elapsed < TimeSpan.FromSeconds(90), $"After 90 seconds still not: {what}.\n{Log}");
            await Task.Delay(200);
        }
    }

    /// <summary>Ends it without a warning, like a power cut. A second time it does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        Browser.Dispose();
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }

        await _process.WaitForExitAsync();
        _process.Dispose();
    }

    private string Log => string.Join('\n', _log.TakeLast(40));

    private void Heard(object sender, DataReceivedEventArgs line)
    {
        if (line.Data is { Length: > 0 } text)
        {
            _log.Enqueue(text);
        }
    }

    private static string Text(Value value, Given given, string address) => value switch
    {
        FixedValue text => text.Text,
        PublicUrlValue => given.PublicUrl,
        InternalUrlValue => address,
        ServiceNameValue => given.ServiceName,
        SettingValue setting => given.Settings[setting.Name],
        SecretValue secret => given.Secrets[secret.Name],
        ConnectionValue connection => given.Connections[connection.Variable],
        _ => throw new NotSupportedException($"{value.GetType().Name} is new, the tests have to learn it."),
    };

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "MatCMS.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests do not run inside of the repository.");
    }

    private static void Assert(bool right, string otherwise) => Xunit.Assert.True(right, otherwise);

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private const string Configuration =
#if DEBUG
        "Debug";
#else
        "Release";
#endif
}
