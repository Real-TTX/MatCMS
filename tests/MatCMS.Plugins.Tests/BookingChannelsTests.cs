using System.Net;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>Sets a static test seam of the booking plugin on every loaded copy of its DLL (each test application loads its own).</summary>
internal static class BookingSeam
{
    public static void Set(string type, string property, object? value)
    {
        foreach (var asm in AssemblyLoadContext.All.SelectMany(c => c.Assemblies).Where(a => a.GetName().Name == "Booking"))
            asm.GetType("MatCMS.Plugin.Booking." + type)?.GetProperty(property)?.SetValue(null, value);
    }

    public static string Text(string html) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, "<(script|style)[\\s\\S]*?</\\1>", " "), "<[^>]+>", " "));

    public static async Task<JsonObject> RunAsync(BookingApp app, string op, JsonObject args, bool allowInternal = false)
    {
        await app.AdminAsync();
        using var scope = app.App.Services.CreateScope();
        return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>().RunOperationAsync(scope.ServiceProvider, op, args, default, allowInternal))!;
    }

    public static void Sql(BookingApp app, string sql)
    {
        using var scope = app.App.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRaw(sql);
    }

    public static List<string> Values(BookingApp app, string sql)
    {
        using var scope = app.App.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.SqlQueryRaw<string>(sql).ToList();
    }

    public static async Task RunJobAsync(BookingApp app, string name)
    {
        using var scope = app.App.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<PluginJobService>().RunNowAsync("booking", name));
    }
}

/// <summary>
/// The booking plugin 0.16, iCal made more reliable: Airbnb's "Reserved" and "Not available" are told apart (only a stay needs a changeover cleaning,
/// the reservation's own link is kept), a calendar that suddenly answers EMPTY does not open the nights at once, the job reads a calendar only when its
/// interval is due, and "Alle jetzt lesen" reads them all. The calendars come from a stand-in handler — the test does not reach the internet.
/// </summary>
public sealed class BookingIcalReliabilityTests(BookingApp app) : IClassFixture<BookingApp>, IDisposable
{
    private const string R = "/admin/p/booking/";

    private sealed class FakeCalendar : HttpMessageHandler
    {
        public string Body = "";
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body, Encoding.UTF8, "text/calendar") });
        }
    }

    private readonly FakeCalendar _cal = new();

    public void Dispose() => BookingSeam.Set("BookingIcal", "HandlerFactory", null);

    private void Serve(string body)
    {
        _cal.Body = body;
        BookingSeam.Set("BookingIcal", "HandlerFactory", (Func<HttpMessageHandler>)(() => new Relay(_cal)));
    }

    /// <summary>The client disposes its handler — a relay keeps the fake (and its counter) alive across calls.</summary>
    private sealed class Relay(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private static string Event(string from, string to, string summary, string uid, string description = "") =>
        $"BEGIN:VEVENT\r\nDTSTAMP:20261130T080000Z\r\nDTSTART;VALUE=DATE:{from}\r\nDTEND;VALUE=DATE:{to}\r\nUID:{uid}\r\nSUMMARY:{summary}\r\n" +
        (description.Length > 0 ? "DESCRIPTION:" + description + "\r\n" : "") + "END:VEVENT\r\n";

    private static string Calendar(params string[] events) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Airbnb Inc//Hosting Calendar//EN\r\n" + string.Concat(events) + "END:VCALENDAR\r\n";

    private async Task<bool> FreeAsync(string unit, string a, string d) =>
        JsonNode.Parse(await app.App.Browser().GetStringAsync($"/buchung/preis?einheit={unit}&anreise={a}&abreise={d}"))!["available"]!.GetValue<bool>();

    private async Task<string> AddFeedAsync(HttpClient admin, string unitName, string portal, string url)
    {
        var unit = Regex.Match(await admin.GetStringAsync(R + "units"), "/admin/p/booking/units/(\\d+)\">" + unitName).Groups[1].Value;
        var res = await BookingApp.PostAsync(admin, R + "channels", new() { ["action"] = "add", ["unit"] = unit, ["portal"] = portal, ["url"] = url });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var feeds = (await BookingSeam.RunAsync(app, "booking.channel.list", new JsonObject()))["data"]!["feeds"]!.AsArray();
        return feeds.Last(f => f!["host"]!.GetValue<string>() == new Uri(url).Host)!["id"]!.ToString();
    }

    [Fact]
    public async Task Airbnb_reservations_and_closed_nights_are_told_apart_and_only_a_stay_needs_a_cleaning()
    {
        var admin = await app.AdminAsync();
        Serve(Calendar(
            Event("20280502", "20280506", "Reserved", "r1@airbnb.com", "Reservation URL: https://www.airbnb.com/hosting/reservations/details/HMTEST123\\nPhone Number (Last 4 Digits): 4711"),
            Event("20280510", "20280513", "Airbnb (Not available)", "c1@airbnb.com")));
        await AddFeedAsync(admin, "Apartment Garten", "Airbnb", "https://garten.example.org/airbnb.ics");
        Assert.False(await FreeAsync("apartment-garten", "2028-05-03", "2028-05-04"));
        Assert.False(await FreeAsync("apartment-garten", "2028-05-11", "2028-05-12"));                 // a closed night is closed all the same

        // the plan links the reservation to Airbnb; the last 4 digits of the phone stay out
        var plan = WebUtility.HtmlDecode(await admin.GetStringAsync(R + "plan?monat=2028-05"));
        Assert.Contains("href=\"https://www.airbnb.com/hosting/reservations/details/HMTEST123\"", plan);
        Assert.DoesNotContain("4711", plan);

        // the cleaning list: the guest's departure on the 6th is a changeover, the host's own closed nights are not
        var cleaning = BookingSeam.Text(await admin.GetStringAsync(R + "cleaning?von=2028-05-01&bis=2028-05-20"));
        Assert.Contains("Airbnb: Reserved", cleaning);
        Assert.DoesNotContain("Not available", cleaning);
    }

    [Fact]
    public async Task A_calendar_that_suddenly_answers_empty_keeps_its_stays_until_a_second_read()
    {
        var admin = await app.AdminAsync();
        Serve(Calendar(Event("20280601", "20280604", "Reserved", "e1@x"), Event("20280610", "20280612", "Reserved", "e2@x"), Event("20280620", "20280625", "Reserved", "e3@x")));
        var feed = await AddFeedAsync(admin, "Apartment Meerblick", "Airbnb", "https://meerblick.example.org/airbnb.ics");
        Assert.False(await FreeAsync("apartment-meerblick", "2028-06-02", "2028-06-03"));

        // Airbnb answers with an empty calendar (an outage): the nights stay taken, the feed says so
        Serve(Calendar());
        await BookingApp.PostAsync(admin, R + "channels", new() { ["action"] = "run", ["id"] = feed });
        Assert.False(await FreeAsync("apartment-meerblick", "2028-06-02", "2028-06-03"));
        Assert.Contains("Leer gelesen", BookingSeam.Text(await admin.GetStringAsync(R + "channels")));
        var listed = (await BookingSeam.RunAsync(app, "booking.channel.list", new JsonObject()))["data"]!["feeds"]!.AsArray().First(f => f!["id"]!.ToString() == feed)!;
        Assert.True(listed["empty_kept"]!.GetValue<bool>());

        // still empty on the next read: now it is believed
        await BookingApp.PostAsync(admin, R + "channels", new() { ["action"] = "run", ["id"] = feed });
        Assert.True(await FreeAsync("apartment-meerblick", "2028-06-02", "2028-06-03"));
        Assert.DoesNotContain("Leer gelesen", BookingSeam.Text(await admin.GetStringAsync(R + "channels")));
    }

    [Fact]
    public async Task The_job_reads_a_calendar_only_when_its_interval_is_due_and_read_all_reads_them_all()
    {
        var admin = await app.AdminAsync();
        Serve(Calendar(Event("20280701", "20280703", "Reserved", "j1@x")));
        await AddFeedAsync(admin, "Ganze Villa", "Booking.com", "https://villa.example.org/booking.ics");
        var before = _cal.Calls;
        await BookingSeam.RunJobAsync(app, "ical-feeds");                                                    // just read: not due for 15 minutes
        Assert.Equal(before, _cal.Calls);

        var res = await BookingApp.PostAsync(admin, R + "channels", new() { ["action"] = "runall", ["id"] = "0" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.True(_cal.Calls > before);
        // Booking.com's own pace is named next to its calendar, and when the calendar last CHANGED
        var page = BookingSeam.Text(await admin.GetStringAsync(R + "channels"));
        Assert.Contains("Booking.com liest den Kalender dieser Seite", page);
        Assert.Contains("geändert", page);
    }

    [Fact]
    public async Task The_job_believes_an_empty_calendar_only_an_hour_after_the_first_empty_read()
    {
        var admin = await app.AdminAsync();
        Serve(Calendar(Event("20280901", "20280904", "Reserved", "h1@x"), Event("20280910", "20280912", "Reserved", "h2@x"), Event("20280920", "20280925", "Reserved", "h3@x")));
        var feed = await AddFeedAsync(admin, "Apartment Garten", "Airbnb", "https://hour.example.org/airbnb.ics");
        void Due() => BookingSeam.Sql(app, "UPDATE p_booking_feeds SET last_run = '2020-01-01 00:00:00' WHERE id = " + feed);
        Serve(Calendar());
        Due(); await BookingSeam.RunJobAsync(app, "ical-feeds");
        Assert.False(await FreeAsync("apartment-garten", "2028-09-02", "2028-09-03"));
        // the job's next read, still empty, minutes later: the portal may still be down — kept
        Due(); await BookingSeam.RunJobAsync(app, "ical-feeds");
        Assert.False(await FreeAsync("apartment-garten", "2028-09-02", "2028-09-03"));
        // an hour after the first empty read it is believed
        BookingSeam.Sql(app, "UPDATE p_booking_feeds SET empty_since = '2020-01-01 00:00:00' WHERE id = " + feed);
        Due(); await BookingSeam.RunJobAsync(app, "ical-feeds");
        Assert.True(await FreeAsync("apartment-garten", "2028-09-02", "2028-09-03"));
    }

    [Fact]
    public async Task A_calendar_read_again_unchanged_is_not_written_again_and_utc_times_are_days_in_the_houses_time()
    {
        var admin = await app.AdminAsync();
        static string Utc(string from, string to) => $"BEGIN:VEVENT\r\nDTSTART:{from}\r\nDTEND:{to}\r\nUID:utc1@x\r\nSUMMARY:Reserved\r\nEND:VEVENT\r\n";
        // 22:00 UTC in summer is midnight in Croatia: the stay is the 2nd to the 4th of October, not the 1st to the 3rd
        Serve(Calendar(Utc("20281001T220000Z", "20281003T220000Z")));
        var feed = await AddFeedAsync(admin, "Apartment Meerblick", "Google Kalender", "https://utc.example.org/cal.ics");
        Assert.True(await FreeAsync("apartment-meerblick", "2028-10-01", "2028-10-02"));
        Assert.False(await FreeAsync("apartment-meerblick", "2028-10-02", "2028-10-03"));
        Assert.False(await FreeAsync("apartment-meerblick", "2028-10-03", "2028-10-04"));
        Assert.True(await FreeAsync("apartment-meerblick", "2028-10-04", "2028-10-05"));

        // the job reads it again, the same calendar: the blocks are the same rows (nothing was rewritten)
        string Blocks() => string.Join(",", BookingSeam.Values(app, "SELECT CAST(id AS TEXT) AS Value FROM p_booking_blocks WHERE source = 'feed:" + feed + "'"));
        var before = Blocks();
        BookingSeam.Sql(app, "UPDATE p_booking_feeds SET last_run = '2020-01-01 00:00:00' WHERE id = " + feed);
        var calls = _cal.Calls;
        await BookingSeam.RunJobAsync(app, "ical-feeds");
        Assert.True(_cal.Calls > calls);                                                                     // it WAS read
        Assert.Equal(before, Blocks());
        // a change is written at once
        Serve(Calendar(Utc("20281001T220000Z", "20281004T220000Z")));
        BookingSeam.Sql(app, "UPDATE p_booking_feeds SET last_run = '2020-01-01 00:00:00' WHERE id = " + feed);
        await BookingSeam.RunJobAsync(app, "ical-feeds");
        Assert.False(await FreeAsync("apartment-meerblick", "2028-10-04", "2028-10-05"));
    }
}

/// <summary>
/// The booking plugin 0.16, the Rentlio connection (a channel manager — the way to Booking.com and Airbnb without their partner programmes). Against a
/// stand-in for Rentlio's REST API: units are mapped to unit types; a portal's reservation arrives by webhook as a REAL booking (guest, persons, the
/// portal's price) on the right unit, its dates read in the houses' time; a change in Rentlio moves the nights, a cancellation frees them; every night
/// taken here closes the unit type in Rentlio (the whole house with its apartments), and only what this site closed is opened again; a webhook with the
/// wrong secret changes nothing; a stay from Rentlio is not cancelled here; a reservation over a night taken here is kept and reported.
/// </summary>
public sealed class BookingRentlioTests(BookingApp app) : IClassFixture<BookingApp>, IDisposable
{
    private const string R = "/admin/p/booking/";
    private const string Key = "rl-test-key";

    /// <summary>Rentlio's API as its documentation describes it: property 7 with three unit types (one unit each), reservations, availrates.</summary>
    private sealed class FakeRentlio : HttpMessageHandler
    {
        public readonly Dictionary<long, JsonObject> Reservations = new();
        public readonly List<(long Type, JsonArray Days)> Writes = new();
        public int ReservationReads;

        private static JsonObject Page(params JsonObject[] items) => new() { ["data"] = new JsonArray(items), ["perPage"] = 100, ["total"] = items.Length };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!request.Headers.TryGetValues("ApiKey", out var keys) || keys.Single() != Key)
                return Answer(new JsonObject { ["message"] = "Invalid authentication credentials" }, HttpStatusCode.Forbidden);
            var path = request.RequestUri!.AbsolutePath.Replace("/v1/", "");
            var query = request.RequestUri.Query;
            var page = Regex.Match(query, "[?&]page=(\\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 1;
            if (page > 1) return Answer(Page());
            lock (Writes)
            {
                switch (path)
                {
                    case "properties": return Answer(Page(new JsonObject { ["id"] = 7, ["name"] = "Villa Test HR" }));
                    case "properties/7/unit-types":
                        return Answer(Page(new JsonObject { ["id"] = 101, ["name"] = "Meerblick", ["maxOccupancy"] = 4 }, new JsonObject { ["id"] = 102, ["name"] = "Garten", ["maxOccupancy"] = 2 },
                            new JsonObject { ["id"] = 103, ["name"] = "Ganze Villa", ["maxOccupancy"] = 8 }));
                    case "properties/7/units":
                        return Answer(Page(new JsonObject { ["id"] = 1001, ["unitTypesId"] = 101 }, new JsonObject { ["id"] = 1002, ["unitTypesId"] = 102 }, new JsonObject { ["id"] = 1003, ["unitTypesId"] = 103 }));
                    case "enums/currencies": return Answer(new JsonArray(new JsonObject { ["id"] = 1, ["code"] = "EUR" }, new JsonObject { ["id"] = 2, ["code"] = "USD" }));
                    case "reservations":
                        ReservationReads++;
                        return Answer(Page(Reservations.Values.Select(r => (JsonObject)r.DeepClone()).ToArray()));
                }
                if (Regex.Match(path, "^reservations/(\\d+)/details$") is { Success: true } d && Reservations.TryGetValue(long.Parse(d.Groups[1].Value), out var res))
                {
                    // the details answer names the guest as "holder", not guestName/guestEmail
                    var details = (JsonObject)res.DeepClone();
                    details["holder"] = new JsonObject { ["name"] = details["guestName"]!.GetValue<string>(), ["email"] = details["guestEmail"]!.GetValue<string>(), ["contactNumber"] = "+385 91 000" };
                    details.Remove("guestName"); details.Remove("guestEmail"); details.Remove("guestContactNumber");
                    return Answer(details);
                }
            }
            if (Regex.Match(path, "^unit-types/(\\d+)/availrates$") is { Success: true } a && request.Method == HttpMethod.Post)
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                var days = body["days"]!.AsArray();
                lock (Writes) Writes.Add((long.Parse(a.Groups[1].Value), (JsonArray)days.DeepClone()));
                return Answer(new JsonObject { ["Updated days"] = days.Count });
            }
            return Answer(new JsonObject { ["message"] = "Not found" }, HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Answer(JsonNode body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

        /// <summary>The days a type was last told about, latest state per day (true = closed).</summary>
        public Dictionary<string, bool> State(long type)
        {
            lock (Writes)
            {
                var state = new Dictionary<string, bool>();
                foreach (var (t, days) in Writes.Where(w => w.Type == type))
                    foreach (var d in days) state[d!["date"]!.GetValue<string>()] = d["closed"]!.GetValue<bool>();
                return state;
            }
        }
    }

    private static readonly FakeRentlio Rentlio = new();
    private static readonly SemaphoreSlim SetUp = new(1, 1);
    private static bool _ready;

    public void Dispose() => BookingSeam.Set("BookingRentlio", "HandlerFactory", null);

    private sealed class Relay(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    /// <summary>Midnight of a day in Croatia as Rentlio stores it — 22:00 or 23:00 UTC the day BEFORE.</summary>
    private static long Unix(string day)
    {
        var d = DateTime.ParseExact(day, "yyyy-MM-dd", null);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        return new DateTimeOffset(d, zone.GetUtcOffset(d)).ToUnixTimeSeconds();
    }

    private static JsonObject Reservation(long id, long unitsId, string arrival, string departure, string guest, string email, string channel, double price, int status = 1, int adults = 2) => new()
    {
        ["id"] = id, ["unitsId"] = unitsId, ["propertiesId"] = 7, ["arrivalDate"] = Unix(arrival), ["departureDate"] = Unix(departure),
        ["totalNights"] = DateOnly.Parse(departure).DayNumber - DateOnly.Parse(arrival).DayNumber, ["status"] = status, ["origin"] = 2, ["otaChannelName"] = channel,
        ["adults"] = adults, ["childrenAbove12"] = 0, ["childrenUnder12"] = 1, ["guestName"] = guest, ["guestEmail"] = email, ["guestContactNumber"] = "+385 91 000",
        ["totalPrice"] = price, ["currencyId"] = 1, ["channelCommissionNominal"] = 96.08, ["note"] = "Ankunft spät", ["modifiedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
    };

    private async Task<HttpClient> ConnectedAsync()
    {
        var admin = await app.AdminAsync();
        BookingSeam.Set("BookingRentlio", "HandlerFactory", (Func<HttpMessageHandler>)(() => new Relay(Rentlio)));
        await SetUp.WaitAsync();
        try
        {
            if (_ready) return admin;
            var res = await BookingApp.PostAsync(admin, R + "_settings?group=booking.ch.group", new() { ["action"] = "save-settings", ["s_rentlio.key"] = Key, ["s_ical.interval"] = "15" });
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            var page = await admin.GetStringAsync(R + "rentlio");
            Assert.Contains("Ganze Villa", page);                                                         // the unit types came from Rentlio
            foreach (var (unit, type) in new[] { ("a1", "101"), ("a2", "102"), ("all", "103") })
            {
                res = await BookingApp.PostAsync(admin, R + "rentlio", new() { ["action"] = "map", ["unit"] = app.Ids[unit].ToString(), ["type"] = type });
                Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            }
            var listed = (await BookingSeam.RunAsync(app, "booking.channel.list", new JsonObject()))["data"]!["rentlio"]!;
            Assert.Equal(3, listed["units"]!.AsArray().Count);
            _ready = true;
            return admin;
        }
        finally { SetUp.Release(); }
    }

    private async Task<string> TokenAsync(HttpClient admin) =>
        Regex.Match(await admin.GetStringAsync(R + "rentlio"), "/buchung/rentlio/([a-f0-9]{40})").Groups[1].Value;

    private async Task<HttpResponseMessage> WebhookAsync(string pathToken, string bodyToken, string type, long id) =>
        await app.App.Browser().PostAsync("/buchung/rentlio/" + pathToken, new StringContent(new JsonObject
        {
            ["token"] = bodyToken,
            ["event"] = new JsonObject { ["type"] = type, ["id"] = Guid.NewGuid().ToString(), ["payload"] = new JsonObject { ["id"] = id, ["status"] = 1 } }
        }.ToJsonString(), Encoding.UTF8, "application/json"));

    private async Task<bool> FreeAsync(string unit, string a, string d) =>
        JsonNode.Parse(await app.App.Browser().GetStringAsync($"/buchung/preis?einheit={unit}&anreise={a}&abreise={d}"))!["available"]!.GetValue<bool>();

    private async Task<JsonObject?> StayAsync(string search) =>
        (await BookingSeam.RunAsync(app, "booking.stay.list", new JsonObject { ["search"] = search }))["data"]!.AsArray().OfType<JsonObject>().FirstOrDefault();

    [Fact]
    public async Task A_portal_booking_arrives_as_a_real_booking_moves_with_a_change_and_frees_its_nights_when_cancelled()
    {
        var admin = await ConnectedAsync();
        var token = await TokenAsync(admin);
        Rentlio.Reservations[5001] = Reservation(5001, 1001, "2028-06-10", "2028-06-14", "Ana Gost", "ana.gost@guest.booking.com", "Booking.com", 640.5);
        var res = await WebhookAsync(token, token, "ota-reservation-received", 5001);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        // a booking — on the right unit, the right days (Rentlio's midnight in Croatia is the day before in UTC), with guest, persons and price
        var stay = await StayAsync("Ana Gost");
        Assert.NotNull(stay);
        Assert.Equal("confirmed", stay!["status"]!.GetValue<string>());
        Assert.Equal("rentlio", stay["source"]!.GetValue<string>());
        Assert.Equal(app.Ids["a1"], stay["unit"]!.GetValue<long>());
        Assert.Equal("2028-06-10", stay["arrival"]!.GetValue<string>());
        Assert.Equal("2028-06-14", stay["departure"]!.GetValue<string>());
        Assert.Equal(64050, stay["total_cents"]!.GetValue<long>());
        Assert.Equal(1, stay["children"]!.GetValue<int>());
        Assert.False(await FreeAsync("apartment-meerblick", "2028-06-11", "2028-06-12"));
        Assert.False(await FreeAsync("ganze-villa", "2028-06-11", "2028-06-12"));                     // the whole house holds its apartment
        var detail = BookingSeam.Text(await admin.GetStringAsync(R + "bookings/" + stay["id"]));
        Assert.Contains("Booking.com · Rentlio", detail);
        Assert.Contains("Preis laut Booking.com", detail);

        // the apartment AND the whole house are closed in Rentlio for those nights — the garden apartment is not
        Assert.True(Rentlio.State(101)["2028-06-10"]);
        Assert.True(Rentlio.State(103)["2028-06-13"]);
        Assert.False(Rentlio.State(103).ContainsKey("2028-06-14"));
        Assert.False(Rentlio.State(102).ContainsKey("2028-06-10"));

        // the guest changes the dates in Booking.com: the job's run moves the nights, the days this site closed open again
        Rentlio.Reservations[5001] = Reservation(5001, 1001, "2028-06-12", "2028-06-16", "Ana Gost", "ana.gost@guest.booking.com", "Booking.com", 700);
        await BookingSeam.RunJobAsync(app, "rentlio-pull");
        stay = await StayAsync("Ana Gost");
        Assert.Equal("2028-06-12", stay!["arrival"]!.GetValue<string>());
        Assert.Equal(70000, stay["total_cents"]!.GetValue<long>());
        Assert.True(await FreeAsync("apartment-meerblick", "2028-06-10", "2028-06-12"));
        Assert.False(await FreeAsync("apartment-meerblick", "2028-06-15", "2028-06-16"));
        Assert.False(Rentlio.State(103)["2028-06-10"]);
        Assert.True(Rentlio.State(103)["2028-06-15"]);

        // cancelled in Booking.com: the booking is cancelled here, the nights are free, Rentlio opens them again
        Rentlio.Reservations[5001]!["status"] = 5;
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(token, token, "ota-reservation-canceled", 5001)).StatusCode);
        Assert.Equal("cancelled", (await StayAsync("Ana Gost"))!["status"]!.GetValue<string>());
        Assert.True(await FreeAsync("apartment-meerblick", "2028-06-12", "2028-06-16"));
        Assert.False(Rentlio.State(101)["2028-06-13"]);
        Assert.False(Rentlio.State(103)["2028-06-15"]);
    }

    [Fact]
    public async Task A_webhook_with_the_wrong_secret_changes_nothing_and_the_content_is_never_believed()
    {
        var admin = await ConnectedAsync();
        var token = await TokenAsync(admin);
        Rentlio.Reservations[5009] = Reservation(5009, 1002, "2028-09-01", "2028-09-05", "Fremd Eindringling", "x@example.org", "Airbnb", 1);
        Assert.Equal(HttpStatusCode.NotFound, (await WebhookAsync(new string('a', 40), token, "ota-reservation-received", 5009)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await WebhookAsync(token, "falsch", "ota-reservation-received", 5009)).StatusCode);
        Assert.Null(await StayAsync("Eindringling"));
        // a webhook naming a reservation Rentlio does not have creates nothing either: only what Rentlio itself answers counts
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(token, token, "ota-reservation-received", 999999)).StatusCode);
        Rentlio.Reservations.Remove(5009);
    }

    [Fact]
    public async Task A_booking_made_here_closes_rentlio_at_once_and_a_stay_from_rentlio_is_not_cancelled_here()
    {
        var admin = await ConnectedAsync();
        var res = await BookingApp.PostAsync(admin, R + "bookings/new", new()
        {
            ["unit"] = app.Ids["a2"].ToString(), ["arrival"] = "2028-07-01", ["departure"] = "2028-07-05", ["adults"] = "2", ["name"] = "Telefon Gast", ["email"] = "telefon@example.org"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        // no job needed: the page hands the change on before it answers
        Assert.True(Rentlio.State(102)["2028-07-01"]);
        Assert.True(Rentlio.State(102)["2028-07-04"]);
        Assert.False(Rentlio.State(102).ContainsKey("2028-07-05"));
        Assert.True(Rentlio.State(103)["2028-07-02"]);
        Assert.False(Rentlio.State(101).ContainsKey("2028-07-02"));

        Rentlio.Reservations[5003] = Reservation(5003, 1003, "2028-10-01", "2028-10-08", "Villa Ganz", "ganz@example.org", "Airbnb", 2100);
        await BookingSeam.RunJobAsync(app, "rentlio-pull");
        var stay = await StayAsync("Villa Ganz");
        Assert.NotNull(stay);
        Assert.Equal(app.Ids["all"], stay!["unit"]!.GetValue<long>());
        Assert.True(Rentlio.State(101)["2028-10-03"]);                                                 // a whole-house stay closes the apartments
        res = await BookingApp.PostAsync(admin, R + "bookings/" + stay["id"], new() { ["action"] = "cancel", ["reason"] = "Test" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("dort geändert oder storniert", BookingSeam.Text(await admin.GetStringAsync(R + "bookings/" + stay["id"])));
        Assert.Equal("confirmed", (await StayAsync("Villa Ganz"))!["status"]!.GetValue<string>());
        var op = await BookingSeam.RunAsync(app, "booking.stay.move", new JsonObject { ["stay"] = stay["id"]!.GetValue<long>(), ["to"] = "cancelled" });
        Assert.Equal("failed", op["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_portal_reservation_over_a_night_taken_here_is_kept_and_reported()
    {
        var admin = await ConnectedAsync();
        await BookingApp.PostAsync(admin, R + "bookings/new", new()
        {
            ["unit"] = app.Ids["a1"].ToString(), ["arrival"] = "2028-08-01", ["departure"] = "2028-08-05", ["adults"] = "2", ["name"] = "Zuerst Hier", ["email"] = "zuerst@example.org"
        });
        Rentlio.Reservations[5002] = Reservation(5002, 1001, "2028-08-03", "2028-08-07", "Doppelt Gast", "doppelt@guest.airbnb.com", "Airbnb", 500);
        await BookingSeam.RunJobAsync(app, "rentlio-pull");
        var stay = await StayAsync("Doppelt Gast");
        Assert.NotNull(stay);
        Assert.False(await FreeAsync("apartment-meerblick", "2028-08-05", "2028-08-06"));               // its free nights are taken
        Assert.Contains("überschneidet sich mit Buchung", BookingSeam.Text(await admin.GetStringAsync(R + "bookings/" + stay!["id"])));
        Assert.Contains("Doppelbuchung über Rentlio · Airbnb", BookingSeam.Text(await admin.GetStringAsync("/admin")));
        // reading the same reservation again changes nothing (no second booking)
        await BookingSeam.RunJobAsync(app, "rentlio-pull");
        var all = (await BookingSeam.RunAsync(app, "booking.stay.list", new JsonObject { ["search"] = "Doppelt Gast" }))["data"]!.AsArray();
        Assert.Single(all);
    }

    [Fact]
    public async Task Unmapping_a_unit_opens_what_this_site_closed_and_the_operation_can_undo_it()
    {
        var admin = await ConnectedAsync();
        await BookingApp.PostAsync(admin, R + "bookings/new", new()
        {
            ["unit"] = app.Ids["a2"].ToString(), ["arrival"] = "2028-11-10", ["departure"] = "2028-11-12", ["adults"] = "1", ["name"] = "Lösen Gast", ["email"] = "loesen@example.org"
        });
        Assert.True(Rentlio.State(102)["2028-11-10"]);
        var answer = await BookingSeam.RunAsync(app, "booking.channel.map", new JsonObject { ["unit"] = app.Ids["a2"], ["type"] = null });
        Assert.Equal("applied", answer["status"]!.GetValue<string>());
        Assert.False(Rentlio.State(102)["2028-11-10"]);                                                 // opened again
        Assert.Equal(102, answer["undo"]!["args"]!["type"]!.GetValue<long>());

        // undo maps it back and closes the taken nights again
        var undo = await BookingSeam.RunAsync(app, "booking." + answer["undo"]!["name"]!.GetValue<string>().Replace("booking.", ""), (JsonObject)answer["undo"]!["args"]!.DeepClone(), allowInternal: true);
        Assert.Equal("applied", undo["status"]!.GetValue<string>());
        Assert.True(Rentlio.State(102)["2028-11-10"]);

        // a unit type belongs to one unit only
        var taken = await BookingSeam.RunAsync(app, "booking.channel.map", new JsonObject { ["unit"] = app.Ids["a1"], ["type"] = 102 });
        Assert.Equal("failed", taken["status"]!.GetValue<string>());
        var types = await BookingSeam.RunAsync(app, "booking.channel.types", new JsonObject());
        Assert.Equal(3, types["data"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_portal_stay_over_a_taken_night_takes_that_night_once_it_is_free_again()
    {
        var admin = await ConnectedAsync();
        var res = await BookingApp.PostAsync(admin, R + "bookings/new", new()
        {
            ["unit"] = app.Ids["a1"].ToString(), ["arrival"] = "2028-11-01", ["departure"] = "2028-11-05", ["adults"] = "2", ["name"] = "Vorher Hier", ["email"] = "vorher@example.org"
        });
        var local = Regex.Match(res.Headers.Location!.OriginalString, "bookings/(\\d+)").Groups[1].Value;
        Rentlio.Reservations[5006] = Reservation(5006, 1001, "2028-11-03", "2028-11-07", "Heil Gast", "heil@guest.airbnb.com", "Airbnb", 500);
        await BookingSeam.RunJobAsync(app, "rentlio-pull");
        var stay = await StayAsync("Heil Gast");
        Assert.Contains("überschneidet sich", BookingSeam.Text(await admin.GetStringAsync(R + "bookings/" + stay!["id"])));

        // the booking here is cancelled: the portal's guest gets the nights at once — never offered on the website, kept closed in Rentlio
        await BookingApp.PostAsync(admin, R + "bookings/" + local, new() { ["action"] = "cancel", ["reason"] = "Test" });
        Assert.False(await FreeAsync("apartment-meerblick", "2028-11-03", "2028-11-04"));
        Assert.True(await FreeAsync("apartment-meerblick", "2028-11-01", "2028-11-03"));
        Assert.DoesNotContain("überschneidet sich", BookingSeam.Text(await admin.GetStringAsync(R + "bookings/" + stay["id"])));
        Assert.True(Rentlio.State(101)["2028-11-03"]);                                                // closed in Rentlio (the push looks 730 days ahead)
        Rentlio.Reservations.Remove(5006);
    }

    [Fact]
    public async Task A_stay_moved_in_rentlio_onto_a_unit_type_not_connected_here_frees_its_nights_here()
    {
        await ConnectedAsync();
        Rentlio.Reservations[5007] = Reservation(5007, 1002, "2028-11-20", "2028-11-23", "Umzug Gast", "umzug@guest.booking.com", "Booking.com", 300);
        await BookingSeam.RunJobAsync(app, "rentlio-pull");
        Assert.False(await FreeAsync("apartment-garten", "2028-11-21", "2028-11-22"));
        // Rentlio moves the guest to a unit (type 109) this site does not know
        var moved = Reservation(5007, 1009, "2028-11-20", "2028-11-23", "Umzug Gast", "umzug@guest.booking.com", "Booking.com", 300);
        moved["unitTypesId"] = 109;
        Rentlio.Reservations[5007] = moved;
        await BookingSeam.RunJobAsync(app, "rentlio-pull");
        Assert.Equal("cancelled", (await StayAsync("Umzug Gast"))!["status"]!.GetValue<string>());
        Assert.True(await FreeAsync("apartment-garten", "2028-11-20", "2028-11-23"));
        Rentlio.Reservations.Remove(5007);
    }
}
