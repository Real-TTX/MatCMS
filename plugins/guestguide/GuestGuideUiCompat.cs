using System.Runtime.CompilerServices;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Toolkit parts newer than the oldest host the guide runs on. A host before API 2.5 has no <c>UiField.ShowWhen</c>: touching it there throws when the
/// method is compiled, so the touch sits in a <see cref="MethodImplOptions.NoInlining"/> helper and its caller falls back to the field as it is — on such a
/// host every field simply shows, which is what the guide did before 0.6 (the server accepts both).
/// </summary>
internal static class GuideUi
{
    /// <summary>The field shows only while the form's field <paramref name="field"/> has one of <paramref name="values"/> (and posts nothing while hidden).</summary>
    public static T When<T>(T f, string field, params string[] values) where T : UiField
    {
        try { return (T)Apply(f, field, values); }
        catch (Exception e) when (e is MissingMethodException or MissingFieldException or TypeLoadException) { return f; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static UiField Apply(UiField f, string field, string[] values) => f with { ShowWhen = new UiShowWhen(field, values) };
}
