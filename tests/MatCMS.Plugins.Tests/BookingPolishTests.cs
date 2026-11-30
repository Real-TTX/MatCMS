using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// The booking plugin 0.17 (the polish pass): an offer can be sent again and never outlives the day of arrival; a guest of the website holds only a few
/// open requests per address; a refused request does not touch the guest card, and a request without a number does not empty it; "erase the guest's
/// data" also takes the address out of the history; the buffer days of a unit are seen by the date picker as by the request.
/// </summary>
public sealed class BookingPolishTests(BookingApp app) : IClassFixture<BookingApp>
{
    private const string R = "/admin/p/booking/";

    private static string Day(int d) => DateTime.UtcNow.Date.AddDays(d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Form(string unit, string arrival, string departure, string email, string phone = "+49 123") => new()
    {
        ["einheit"] = unit, ["anreise"] = arrival, ["abreise"] = departure, ["erwachsene"] = "2", ["kinder"] = "0",
        ["name"] = "Paula Gast", ["email"] = email, ["telefon"] = phone, ["nachricht"] = "", ["consent"] = "1"
    };

    private async Task<HttpResponseMessage> AskAsync(Dictionary<string, string> form)
    {
        await app.AdminAsync();                                                     // also resets the host's per-address POST limit
        return await app.App.Browser().PostAsync("/buchung/anfrage", new FormUrlEncodedContent(form));
    }

    private async Task<(string Path, long Id)> RequestAsync(string unit, string arrival, string departure, string email, string phone = "+49 123")
    {
        var res = await AskAsync(Form(unit, arrival, departure, email, phone));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var admin = await app.AdminAsync();
        var id = Regex.Matches(await admin.GetStringAsync(R + "bookings?tab=alle"), "/admin/p/booking/bookings/(\\d+)\"").Select(m => long.Parse(m.Groups[1].Value)).Max();
        return (res.Headers.Location!.OriginalString.Split('?')[0], id);
    }

    /// <summary>Plain SQL; values that carry braces (JSON) go in as parameters ({0} …) — a brace in the text itself is read as a placeholder.</summary>
    private void Sql(string sql, params object[] args)
    {
        using var scope = app.App.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRaw(sql, args);
    }

    private string Value(string sql)
    {
        using var scope = app.App.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.SqlQueryRaw<string>(sql).ToList().Single();
    }

    private static string Text(string html) => BookingSeam.Text(html);

    [Fact]
    public async Task An_offer_can_be_sent_again_and_never_outlives_the_day_of_arrival()
    {
        var (path, id) = await RequestAsync("apartment-garten", Day(3), Day(6), "angebot@example.org");
        var admin = await app.AdminAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await BookingApp.PostAsync(admin, R + "bookings/" + id, new() { ["action"] = "offer", ["adjust"] = "0", ["days"] = "30" })).StatusCode);
        // valid for 30 days asked — but the stay begins in three: the offer ends with the day of arrival
        var until = DateTime.Parse(Value("SELECT offer_until AS Value FROM p_booking_bookings WHERE id = " + id), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        Assert.True(until < DateTime.UtcNow.AddDays(5), "offer valid until " + until.ToString("o"));

        // the guest opens the offer — then the host sends it again with a discount: the page opened before cannot book the new terms
        var guest = app.App.Browser();                                                   // one browser: the token belongs to its cookie
        var stale = await guest.GetStringAsync(path);
        var again = await BookingApp.PostAsync(admin, R + "bookings/" + id, new() { ["action"] = "offer", ["adjust"] = "-20", ["adjust_text"] = "Kurzfristig", ["days"] = "2" });
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        var detail = Text(await admin.GetStringAsync(R + "bookings/" + id));
        Assert.Contains("Angebot erneut geschickt (Kurzfristig)", detail);
        Assert.Contains("Kurzfristig", Text(await app.App.Browser().GetStringAsync(path)));
        var old = await guest.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["action"] = "accept", ["v"] = Regex.Match(stale, "name=\"v\" value=\"([^\"]+)\"").Groups[1].Value, ["__RequestVerificationToken"] = AppFactory.Token(stale)!
        }));
        Assert.Equal(HttpStatusCode.Redirect, old.StatusCode);
        Assert.Equal("offer", Value("SELECT status AS Value FROM p_booking_bookings WHERE id = " + id));

        // the arrival day has passed: the guest's page offers nothing to accept, and an accept posted anyway changes nothing
        var page = await guest.GetStringAsync(path);
        Sql($"UPDATE p_booking_bookings SET arrival = '{Day(-2)}', departure = '{Day(1)}', offer_until = '2099-01-01 00:00:00' WHERE id = {id}");
        var accept = await guest.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["action"] = "accept", ["v"] = Regex.Match(page, "name=\"v\" value=\"([^\"]+)\"").Groups[1].Value, ["__RequestVerificationToken"] = AppFactory.Token(page)!
        }));
        Assert.Equal(HttpStatusCode.Redirect, accept.StatusCode);
        Assert.Equal("offer", Value("SELECT status AS Value FROM p_booking_bookings WHERE id = " + id));
        Assert.DoesNotContain("name=\"action\" value=\"accept\"", await app.App.Browser().GetStringAsync(path));
        // and the host cannot send an offer for a stay whose arrival is over: refused with the reason, nothing written
        var history = Value("SELECT history AS Value FROM p_booking_bookings WHERE id = " + id);
        var late = await BookingApp.PostAsync(admin, R + "bookings/" + id, new() { ["action"] = "offer", ["adjust"] = "0", ["days"] = "3" });
        Assert.Equal(HttpStatusCode.Redirect, late.StatusCode);
        Assert.Equal(history, Value("SELECT history AS Value FROM p_booking_bookings WHERE id = " + id));
        Sql("UPDATE p_booking_bookings SET status = 'cancelled' WHERE id = " + id);
        Sql("DELETE FROM p_booking_nights WHERE booking_id = " + id);
    }

    [Fact]
    public async Task One_address_holds_only_a_few_open_requests_on_the_website()
    {
        const string email = "viele@example.org";
        for (var i = 0; i < 3; i++)
            await RequestAsync("apartment-garten", $"2031-0{i + 3}-01", $"2031-0{i + 3}-04", email);
        var fourth = await AskAsync(Form("apartment-garten", "2031-07-01", "2031-07-04", email));
        Assert.Equal(HttpStatusCode.OK, fourth.StatusCode);                                              // the form's error page, not the guest page
        Assert.Contains("schon mehrere Anfragen offen", Text(await fourth.Content.ReadAsStringAsync()));
        // another address is not held up by that
        await RequestAsync("apartment-garten", "2031-07-01", "2031-07-04", "andere@example.org");
    }

    [Fact]
    public async Task A_refused_request_leaves_the_guest_card_alone_and_a_missing_phone_never_empties_it()
    {
        const string email = "karte@example.org";
        await RequestAsync("apartment-meerblick", "2031-09-01", "2031-09-05", email, "+385 91 111");
        Assert.Equal("+385 91 111", Value($"SELECT phone AS Value FROM p_booking_guests WHERE email = '{email}'"));

        // somebody asks for the same nights under that address with another number: refused (taken) — the card keeps its number
        var refused = await AskAsync(Form("apartment-meerblick", "2031-09-02", "2031-09-04", email, "+49 999"));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Equal("+385 91 111", Value($"SELECT phone AS Value FROM p_booking_guests WHERE email = '{email}'"));

        // a request without a number keeps the number; a new one replaces it
        await RequestAsync("apartment-meerblick", "2031-10-01", "2031-10-05", email, "");
        Assert.Equal("+385 91 111", Value($"SELECT phone AS Value FROM p_booking_guests WHERE email = '{email}'"));
        await RequestAsync("apartment-meerblick", "2031-11-01", "2031-11-05", email, "+385 98 222");
        Assert.Equal("+385 98 222", Value($"SELECT phone AS Value FROM p_booking_guests WHERE email = '{email}'"));
    }

    [Fact]
    public async Task Erasing_a_guest_takes_the_address_out_of_the_history_too()
    {
        const string email = "loeschen@example.org";
        var (_, id) = await RequestAsync("apartment-garten", "2031-12-01", "2031-12-05", email);
        var admin = await app.AdminAsync();
        await BookingApp.PostAsync(admin, R + "bookings/" + id, new() { ["action"] = "decline", ["reason"] = "Belegt." });
        // what a mail that went out writes into the history
        Sql("UPDATE p_booking_bookings SET history = {0} WHERE id = {1}",
            "[{\"at\":\"2026-01-01T00:00:00.0000000Z\",\"text\":\"Mail an den Gast: verschickt an " + email + "\"}]", id);
        var guest = Value($"SELECT CAST(id AS TEXT) AS Value FROM p_booking_guests WHERE email = '{email}'");
        var res = await BookingApp.PostAsync(admin, R + "guests/" + guest, new() { ["action"] = "erase" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var history = Value("SELECT history AS Value FROM p_booking_bookings WHERE id = " + id);
        Assert.DoesNotContain(email, history);
        Assert.Contains("verschickt an (gel", history);                                             // the JSON writes ö as an escape
        Assert.Equal("", Value("SELECT COALESCE(email, '') AS Value FROM p_booking_bookings WHERE id = " + id));
    }

    [Fact]
    public async Task The_buffer_days_of_a_unit_are_taken_for_the_date_picker_as_for_a_request()
    {
        var admin = await app.AdminAsync();
        Sql("UPDATE p_booking_units SET buffer_days = 1 WHERE slug = 'apartment-garten'");
        try
        {
            var res = await BookingApp.PostAsync(admin, R + "bookings/new", new()
            {
                ["unit"] = app.Ids["a2"].ToString(), ["arrival"] = "2032-02-10", ["departure"] = "2032-02-14", ["adults"] = "2", ["name"] = "Puffer Gast", ["email"] = ""
            });
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            var busy = JsonNode.Parse(await app.App.Browser().GetStringAsync("/buchung/belegung?einheit=apartment-garten&von=2032-02-07&bis=2032-02-17"))!;
            var taken = busy["taken"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
            Assert.Equal(new[] { "2032-02-09", "2032-02-10", "2032-02-11", "2032-02-12", "2032-02-13", "2032-02-14" }, taken);   // a cleaning day on each side
            // the request sees the same: arriving on the departure day is refused, a day later is fine
            var refused = await AskAsync(Form("apartment-garten", "2032-02-14", "2032-02-16", "puffer@example.org"));
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            await RequestAsync("apartment-garten", "2032-02-15", "2032-02-17", "puffer2@example.org");
        }
        finally { Sql("UPDATE p_booking_units SET buffer_days = 0 WHERE slug = 'apartment-garten'"); }
    }
}
