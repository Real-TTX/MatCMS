using System.Security.Cryptography;
using System.Text;

namespace MatCMS.Plugin.Booking;

/// <summary>
/// "Daten löschen" for a guest — on this site AND across a federation (0.20). Erasing used to stop at the own site and the central site's mirror: the
/// central card index (with a remembered check-in) and the copies the other houses keep stayed. Now an erasure leaves a TOMBSTONE that names the guest
/// only by the SHA-256 of the address (table <c>erased</c>), never by the address itself:
/// <list type="bullet">
/// <item>a house sends its tombstones to the central site (<c>DELETE /api/v1/booking/guests?hash=…</c>, with the next push), which erases its card and
/// mirror and keeps the tombstone;</item>
/// <item>the central site hands its tombstones to the houses with the next pull (<c>erased</c> in <c>GET guests</c>), each erases its copy;</item>
/// <item>a site where the guest still has a COMING stay keeps the card (the stay needs it) — an erasure is refused here in the admin for the same
/// reason. Such a card is not erased later by itself; the operator erases it after the stay.</item>
/// </list>
/// A stay is never deleted (bookkeeping): it is anonymised, its links stop working.
/// </summary>
public static class BookingErase
{
    public const string TErased = "erased";

    public static void Declare(IDataBuilder b) =>
        // hash = SHA-256 of the lower-case address; sent = a house has handed it to the central site (on the central site: always 1)
        b.Table(TErased, t => t.Text("hash", required: true).Timestamp("at").Int("sent", def: "0").UniqueIndex("hash").Index("at"));

    public static string Hash(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((email ?? "").Trim().ToLowerInvariant()))).ToLowerInvariant();

    public enum Outcome { Erased, Busy, Unknown }

    /// <summary>
    /// Erases a guest here: the card, the contact on every stay (by card and by address), the stays' links and what other houses reported about him
    /// (the central site's mirror). Refused (<see cref="Outcome.Busy"/>) while a stay of his here — or, on the central site, a reported one — is still to
    /// come. <paramref name="stays"/> = how many stays were anonymised.
    /// </summary>
    public static async Task<(Outcome Outcome, int Stays)> EraseAsync(IPluginData data, DataRow guest, CancellationToken ct)
    {
        var email = guest.Text("email");
        var bookings = (await data.Table(BookingStore.TBookings).QueryAsync(DataQuery.Everything.Eq("guest_id", guest.Id), ct))
            .Concat(email.Length > 0 ? await data.Table(BookingStore.TBookings).QueryAsync(DataQuery.Everything.Eq("email", email), ct) : new List<DataRow>())
            .DistinctBy(r => r.Id).Select(BookingFlow.Map).ToList();
        var today = B.Today;
        if (bookings.Any(b => b.Holds && b.Departure >= today)) return (Outcome.Busy, 0);
        // on the central site of a federation: also not while another house reports a coming stay of this guest (its next report would write the
        // data back into the mirror)
        if (email.Length > 0 && (await data.Table(BookingStore.TRemoteStays).QueryAsync(DataQuery.Everything.Eq("email", email)
                .Where("departure", DataOp.Ge, B.Iso(today)).Where("status", DataOp.In, new List<string> { BookingStatus.Request, BookingStatus.Offer, BookingStatus.Confirmed }), ct)).Count > 0)
            return (Outcome.Busy, 0);
        foreach (var b in bookings)
        {
            // the history names the address too ("verschickt an …")
            await data.Table(BookingStore.TBookings).UpdateAsync(b.Id, new Dictionary<string, object?>
            {
                ["name"] = "(gelöscht)", ["email"] = "", ["phone"] = "", ["message"] = "", ["guest_id"] = 0, ["updated"] = DateTime.UtcNow,
                ["history"] = BookingFlow.HistoryWithout(b, email)
            }, ct);
            await data.Table(BookingStore.TKeys).DeleteWhereAsync(DataQuery.Everything.Eq("booking_id", b.Id), ct);
            await BookingFlow.NoteAsync(data, b.Id, "Daten des Gastes gelöscht (Name, Kontakt, Nachricht); die Buchung bleibt für die Buchhaltung.", ct);
        }
        if (email.Length > 0)
            await data.Table(BookingStore.TRemoteStays).UpdateWhereAsync(DataQuery.Everything.Eq("email", email), new Dictionary<string, object?>
            {
                ["name"] = "(gelöscht)", ["email"] = "", ["phone"] = "", ["message"] = ""
            }, ct);
        await data.Table(BookingStore.TGuests).DeleteAsync(guest.Id, ct);
        return (Outcome.Erased, bookings.Count);
    }

    /// <summary>The card whose address has this hash, or null. A scan — the card index of holiday homes is small, and the address itself never travels.</summary>
    public static async Task<DataRow?> FindByHashAsync(IPluginData data, string hash, CancellationToken ct)
    {
        foreach (var row in await data.Table(BookingStore.TGuests).QueryAsync(DataQuery.Everything, ct))
            if (string.Equals(Hash(row.Text("email")), hash, StringComparison.Ordinal)) return row;
        return null;
    }

    /// <summary>Notes a tombstone (once per address). <paramref name="sent"/>: nothing left to hand on from here.</summary>
    public static async Task RememberAsync(IPluginData data, string hash, bool sent, CancellationToken ct)
    {
        var t = data.Table(TErased);
        if (await t.FindAsync(DataQuery.Everything.Eq("hash", hash), ct) is { } row)
        {
            if (sent && row.Int("sent") == 0) await t.UpdateAsync(row.Id, new Dictionary<string, object?> { ["sent"] = 1 }, ct);
            return;
        }
        try { await t.InsertAsync(new Dictionary<string, object?> { ["hash"] = hash, ["at"] = DateTime.UtcNow, ["sent"] = sent ? 1 : 0 }, ct); }
        catch { /* written in parallel — the same tombstone */ }
    }

    public static bool IsHash(string? s) => s is { Length: 64 } && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
