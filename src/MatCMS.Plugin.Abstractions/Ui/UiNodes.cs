namespace MatCMS.Plugin;

// The component model. A plugin does not write HTML; it describes a screen as a tree of these records and
// the host draws it with the admin's own building blocks (or, for a public page, the site's). That is what
// makes a plugin's pages conform by construction — dark mode, phone layout, icons, dialogs, antiforgery —
// and lets the library change without a plugin being rebuilt. Plain immutable data, no framework behind it.

/// <summary>The tone of an alert, badge or tile.</summary>
public enum UiTone
{
    /// <summary>Neutral.</summary>
    Default,
    /// <summary>Greyed out: "draft", "off".</summary>
    Muted,
    /// <summary>Informative.</summary>
    Info,
    /// <summary>Something went well.</summary>
    Success,
    /// <summary>Needs attention.</summary>
    Warning,
    /// <summary>Something failed.</summary>
    Error
}

/// <summary>The look of a button.</summary>
public enum UiButtonKind
{
    /// <summary>The main action of a screen.</summary>
    Primary,
    /// <summary>A secondary action.</summary>
    Ghost,
    /// <summary>A destructive action.</summary>
    Danger
}

/// <summary>The input types a <see cref="UiInput"/> offers.</summary>
public enum UiInputType
{
    /// <summary>Single-line text.</summary>
    Text,
    /// <summary>E-mail address.</summary>
    Email,
    /// <summary>Web address.</summary>
    Url,
    /// <summary>A number.</summary>
    Number,
    /// <summary>A secret; the value is never sent back to the browser.</summary>
    Password,
    /// <summary>A date.</summary>
    Date,
    /// <summary>A date and time.</summary>
    DateTime,
    /// <summary>A colour.</summary>
    Color,
    /// <summary>A telephone number.</summary>
    Tel
}

/// <summary>Any component. Build them with the <see cref="Ui"/> factory.</summary>
public abstract record UiNode;

/// <summary>Components one below the other.</summary>
/// <param name="Children">The components.</param>
public sealed record UiStack(IReadOnlyList<UiNode> Children) : UiNode;

/// <summary>Components next to each other, wrapping on a narrow screen.</summary>
/// <param name="Children">The components.</param>
public sealed record UiInline(IReadOnlyList<UiNode> Children) : UiNode;

/// <summary>Components in a responsive grid of equal columns.</summary>
/// <param name="Children">The components.</param>
public sealed record UiGrid(IReadOnlyList<UiNode> Children) : UiNode
{
    /// <summary>The narrowest a column may get, in pixels, before the grid wraps. Default 240.</summary>
    public int MinWidth { get; init; } = 240;
}

/// <summary>One entry of a screen's own sub-menu (<see cref="UiSplit"/>).</summary>
public sealed record UiNavItem(string Label, string Href)
{
    /// <summary>A Tabler icon name (<c>ti-truck-delivery</c>); null = none.</summary>
    public string? Icon { get; init; }
    /// <summary>The entry of the page being shown.</summary>
    public bool Active { get; init; }
    /// <summary>A small heading above this entry (and the ones after it, until another is given).</summary>
    public string? Heading { get; init; }
    /// <summary>A counter or a short state next to the label.</summary>
    public string? Badge { get; init; }
}

/// <summary>
/// A screen with a sub-menu: a list of links on the left, the content on the right (on a narrow screen the list sits above). For a group of related pages — the conditions of a
/// shop, the settings of a plugin — where a row of tabs is too small and a line per page in the sidebar too many.
/// </summary>
public sealed record UiSplit(IReadOnlyList<UiNavItem> Nav, IReadOnlyList<UiNode> Children) : UiNode;

/// <summary>A main column and a narrower side column next to it (below it on a narrow screen) — an editor with its settings at the side. Inside a form the fields of both columns belong to the form.</summary>
public sealed record UiColumns(IReadOnlyList<UiNode> Main, IReadOnlyList<UiNode> Side) : UiNode;

/// <summary>A panel.</summary>
/// <param name="Children">The content.</param>
public sealed record UiCard(IReadOnlyList<UiNode> Children) : UiNode
{
    /// <summary>Optional heading.</summary>
    public string? Title { get; init; }
}

/// <summary>The head of a screen: title, an optional line below and actions at the right. In the back
/// office the topbar already shows the title, so a screen usually leaves it out and uses this for actions only.</summary>
public sealed record UiPageHead : UiNode
{
    /// <summary>Heading; null leaves it to the topbar.</summary>
    public string? Title { get; init; }
    /// <summary>A muted line.</summary>
    public string? Subtitle { get; init; }
    /// <summary>Buttons at the right.</summary>
    public IReadOnlyList<UiNode> Actions { get; init; } = Array.Empty<UiNode>();
}

/// <summary>A heading.</summary>
/// <param name="Text">The text.</param>
/// <param name="Level">2 to 4.</param>
public sealed record UiHeading(string Text, int Level = 2) : UiNode;

/// <summary>A paragraph.</summary>
/// <param name="Text">The text (encoded for you).</param>
public sealed record UiText(string Text) : UiNode
{
    /// <summary>Greyed out.</summary>
    public bool Muted { get; init; }
    /// <summary>Monospaced.</summary>
    public bool Mono { get; init; }
    /// <summary>Inline (no paragraph around it), for a table cell.</summary>
    public bool Inline { get; init; }
    /// <summary>Emphasised (the name in a list row).</summary>
    public bool Strong { get; init; }
}

/// <summary>A link in running text.</summary>
/// <param name="Text">The visible text.</param>
/// <param name="Href">The target.</param>
public sealed record UiLink(string Text, string Href) : UiNode
{
    /// <summary>Opens in a new tab.</summary>
    public bool NewTab { get; init; }
}

/// <summary>A picture, e.g. a thumbnail in a table.</summary>
/// <param name="Src">The address.</param>
/// <param name="Alt">The alternative text.</param>
public sealed record UiImg(string Src, string Alt = "") : UiNode
{
    /// <summary>Edge length in pixels of the square the picture is cropped into; 0 = natural size, at most the width of its container.</summary>
    public int Size { get; init; } = 48;
}

/// <summary>Raw HTML. The way out when no component fits; the tests warn about fixed colours and style blocks in it.
/// Never put visitor input in here unencoded.</summary>
/// <param name="Html">The markup, emitted as is.</param>
public sealed record UiHtml(string Html) : UiNode;

/// <summary>A status banner.</summary>
/// <param name="Text">The message.</param>
/// <param name="Tone">Its tone.</param>
public sealed record UiAlert(string Text, UiTone Tone = UiTone.Info) : UiNode;

/// <summary>A row of small pills, e.g. the tags of a post.</summary>
/// <param name="Items">The texts.</param>
public sealed record UiChips(IReadOnlyList<string> Items) : UiNode;

/// <summary>A small pill, e.g. "active".</summary>
/// <param name="Text">The text.</param>
/// <param name="Tone">Its tone.</param>
public sealed record UiBadge(string Text, UiTone Tone = UiTone.Default) : UiNode;

/// <summary>The "nothing here yet" state.</summary>
/// <param name="Text">What to say.</param>
public sealed record UiEmpty(string Text) : UiNode;

/// <summary>One line of a <see cref="UiKeyValue"/>.</summary>
/// <param name="Label">The name.</param>
/// <param name="Value">The value.</param>
public sealed record UiKeyValueItem(string Label, string Value);

/// <summary>Label/value pairs.</summary>
/// <param name="Items">The lines.</param>
public sealed record UiKeyValue(IReadOnlyList<UiKeyValueItem> Items) : UiNode;

/// <summary>One figure of a <see cref="UiStats"/> row.</summary>
/// <param name="Label">What it counts.</param>
/// <param name="Value">The figure.</param>
public sealed record UiStat(string Label, string Value)
{
    /// <summary>A small line below the figure.</summary>
    public string? Hint { get; init; }
    /// <summary>Warning or error colours the tile's edge.</summary>
    public UiTone Tone { get; init; }
    /// <summary>Makes the tile a link.</summary>
    public string? Href { get; init; }
}

/// <summary>A row of figures.</summary>
/// <param name="Items">The tiles.</param>
public sealed record UiStats(IReadOnlyList<UiStat> Items) : UiNode;

/// <summary>A link that looks like a button, or — inside a <see cref="UiForm"/> without an <see cref="Href"/> — a submit button.</summary>
/// <param name="Label">The text.</param>
public sealed record UiButton(string Label) : UiNode
{
    /// <summary>Target; null makes it a submit button of the surrounding form.</summary>
    public string? Href { get; init; }
    /// <summary>A Tabler icon name (<c>ti-plus</c>).</summary>
    public string? Icon { get; init; }
    /// <summary>The look.</summary>
    public UiButtonKind Kind { get; init; } = UiButtonKind.Primary;
    /// <summary>The compact size.</summary>
    public bool Small { get; init; }
    /// <summary>Only the icon is drawn (the label stays as tooltip and for screen readers). Needs an <see cref="Icon"/>.</summary>
    public bool IconOnly { get; init; }
    /// <summary>Submit buttons: the field name that tells several buttons of one form apart (usually <c>action</c>).</summary>
    public string? Name { get; init; }
    /// <summary>Submit buttons: the value sent under <see cref="Name"/>.</summary>
    public string? Value { get; init; }
    /// <summary>Asks first, in the admin's own dialog.</summary>
    public string? Confirm { get; init; }
    /// <summary>A link opens in a new tab.</summary>
    public bool NewTab { get; init; }
    /// <summary>Not a submit button although it has no <see cref="Href"/>: a button whose click a script handles (a <c>data-</c> hook).</summary>
    public bool NoSubmit { get; init; }
    /// <summary>Opens the <see cref="UiDialog"/> with this id instead of navigating.</summary>
    public string? Opens { get; init; }
    /// <summary><c>data-*</c> attributes (key without the prefix) — the documented hooks of the library's scripts.</summary>
    public IReadOnlyDictionary<string, string>? Data { get; init; }
}

/// <summary>A one-button POST on its own: a row action such as "delete" or "publish", with the antiforgery token.</summary>
/// <param name="Label">The text.</param>
/// <param name="Hidden">The fields it posts (usually <c>action</c> and an id).</param>
public sealed record UiAction(string Label, IReadOnlyDictionary<string, string> Hidden) : UiNode
{
    /// <summary>The look.</summary>
    public UiButtonKind Kind { get; init; } = UiButtonKind.Ghost;
    /// <summary>A Tabler icon instead of text (the label stays as tooltip).</summary>
    public string? Icon { get; init; }
    /// <summary>Show the label next to the icon instead of the icon alone.</summary>
    public bool WithLabel { get; init; }
    /// <summary>Asks first.</summary>
    public string? Confirm { get; init; }
}

/// <summary>A modal dialog opened by a <see cref="UiButton"/> with <see cref="UiButton.Opens"/>.</summary>
/// <param name="Id">Its id; unique on the page.</param>
/// <param name="Title">The heading.</param>
/// <param name="Children">The content.</param>
public sealed record UiDialog(string Id, string Title, IReadOnlyList<UiNode> Children) : UiNode;

/// <summary>A form. Posts to the current page unless <see cref="Action"/> is set; the host adds the antiforgery token.</summary>
/// <param name="Children">Fields and buttons.</param>
public sealed record UiForm(IReadOnlyList<UiNode> Children) : UiNode
{
    /// <summary>Fields sent with every submit.</summary>
    public IReadOnlyDictionary<string, string>? Hidden { get; init; }
    /// <summary>Another local path to post to.</summary>
    public string? Action { get; init; }
    /// <summary>The form carries file inputs.</summary>
    public bool Upload { get; init; }
    /// <summary>Narrow column (a settings card) instead of the wide editor column.</summary>
    public bool Narrow { get; init; }
    /// <summary>An id for scripts and anchors.</summary>
    public string? Id { get; init; }
}

/// <summary>A row of the buttons at the bottom of a form.</summary>
/// <param name="Children">The buttons.</param>
public sealed record UiFormActions(IReadOnlyList<UiNode> Children) : UiNode;

/// <summary>A hidden form field.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Value">Value.</param>
public sealed record UiHidden(string Name, string Value) : UiNode;

/// <summary>A labelled form field.</summary>
/// <param name="Name">The field name the value is posted under.</param>
/// <param name="Label">The label.</param>
public abstract record UiField(string Name, string Label) : UiNode
{
    /// <summary>A small help line below the field.</summary>
    public string? Help { get; init; }
    /// <summary>The form is not accepted without a value.</summary>
    public bool Required { get; init; }
    /// <summary>Not editable.</summary>
    public bool Disabled { get; init; }
    /// <summary>An id for scripts and for the label; generated from the name when empty.</summary>
    public string? Id { get; init; }
    /// <summary>
    /// Shown only while another field of the same form has one of the given values (API 2.5) — "own number" only after "own" is chosen. A hidden
    /// field is also DISABLED, so it posts nothing: the server keeps what it stored and must not read a missing value as "cleared". Without the
    /// browser's script (or on an older host) every field shows, so the server must accept both.
    /// </summary>
    public UiShowWhen? ShowWhen { get; init; }
}

/// <summary>
/// The condition of <see cref="UiField.ShowWhen"/>: the field named <paramref name="Field"/> (a select's value, a checkbox's "true" when ticked and "" when
/// not, a text's value) has one of <paramref name="Values"/>. A controlling field that is itself hidden counts as "". A value may not contain "|".
/// </summary>
public sealed record UiShowWhen(string Field, IReadOnlyList<string> Values);

/// <summary>A single-line input.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiInput(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>Current value. Ignored for <see cref="UiInputType.Password"/>.</summary>
    public string Value { get; init; } = "";
    /// <summary>The kind of input.</summary>
    public UiInputType Type { get; init; }
    /// <summary>Greyed hint while empty.</summary>
    public string? Placeholder { get; init; }
    /// <summary>Lower bound of a number.</summary>
    public string? Min { get; init; }
    /// <summary>Upper bound of a number.</summary>
    public string? Max { get; init; }
    /// <summary>Step of a number (<c>0.01</c> for money).</summary>
    public string? Step { get; init; }
    /// <summary>Longest accepted text.</summary>
    public int MaxLength { get; init; }
}

/// <summary>A multi-line input.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiTextArea(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>Current value.</summary>
    public string Value { get; init; } = "";
    /// <summary>Visible lines.</summary>
    public int Rows { get; init; } = 4;
    /// <summary>Greyed hint while empty.</summary>
    public string? Placeholder { get; init; }
}

/// <summary>One choice of a <see cref="UiSelect"/>.</summary>
/// <param name="Value">The value posted.</param>
/// <param name="Label">The text shown.</param>
public sealed record UiOption(string Value, string Label);

/// <summary>One choice out of a list.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiSelect(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The selected value.</summary>
    public string Value { get; init; } = "";
    /// <summary>The choices.</summary>
    public IReadOnlyList<UiOption> Options { get; init; } = Array.Empty<UiOption>();
}

/// <summary>A switch. Posts <c>true</c> when ticked and nothing when not — read it with <c>ctx.Request.Form.ContainsKey</c> or <c>F(name) == "true"</c>.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">The text next to the box.</param>
public sealed record UiCheckbox(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>Ticked.</summary>
    public bool Checked { get; init; }
}

/// <summary>Several switches under one label — any number of <see cref="Options"/> ticked. Each box posts <c>true</c> under <c>{Name}~{index}</c> (its position in
/// <see cref="Options"/>), so read it by position and never take a posted value as one of yours.</summary>
/// <param name="Name">Field name (the boxes are <c>{Name}~0</c>, <c>{Name}~1</c> …).</param>
/// <param name="Label">The label above the boxes.</param>
public sealed record UiCheckList(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The boxes, in order.</summary>
    public IReadOnlyList<UiOption> Options { get; init; } = Array.Empty<UiOption>();
    /// <summary>The values of the ticked boxes.</summary>
    public IReadOnlyCollection<string> Checked { get; init; } = Array.Empty<string>();
}

/// <summary>A file chosen on the visitor's computer and posted with the form (the form must be <see cref="UiForm.Upload"/>). It arrives in
/// <see cref="RequestData.Files"/>, not in <see cref="RequestData.Form"/>. For a private file (a product download) — a picture for the site
/// belongs in <see cref="UiImage"/>, which uses the media library.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiFile(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>File types the picker offers (<c>.pdf,.zip</c> or <c>image/*</c>); the browser's hint, not a check — validate on the server.</summary>
    public string? Accept { get; init; }
}

/// <summary>An image from the media library, with preview and picker. Posts the file's URL.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiImage(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The URL of the current image, or "".</summary>
    public string Value { get; init; } = "";
    /// <summary>When set, the field also offers a FOCUS: the editor clicks into the picture the point that must stay visible when a tile crops it,
    /// and it is posted under this name as a CSS position (<c>"30% 20%"</c>; "" = <see cref="FocusDefault"/>, nothing chosen).</summary>
    public string? FocusName { get; init; }
    /// <summary>The focus chosen so far ("" = none).</summary>
    public string Focus { get; init; } = "";
    /// <summary>The position used while no focus is chosen (the default of the site or the picture), shown in the preview. "50% 50%" when empty.</summary>
    public string? FocusDefault { get; init; }
}

/// <summary>Several images (gallery) or files (attachments) from the media library, ordered and removable.
/// Posts a JSON array: <c>[{"url","alt"}]</c> for images, <c>[{"url","name"}]</c> for files.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiMediaList(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The current list as the JSON described above.</summary>
    public string Value { get; init; } = "[]";
    /// <summary>Files (attachments) instead of images.</summary>
    public bool Files { get; init; }
}

/// <summary>Formatted text with a small toolbar. Posts HTML; the host sanitises nothing, so treat it like any editor input.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiRichText(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The current HTML.</summary>
    public string Value { get; init; } = "";
    /// <summary>Minimum height in pixels.</summary>
    public int MinHeight { get; init; } = 220;
}

/// <summary>Tags as chips. Posts the tags comma-separated.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiTags(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The current tags, comma-separated.</summary>
    public string Value { get; init; } = "";
    /// <summary>Existing tags offered as one-click chips.</summary>
    public IReadOnlyList<string> Suggestions { get; init; } = Array.Empty<string>();
}

/// <summary>
/// One choice out of a list too long for a drop-down (events, customers, products …): MatUi's select whose options come from the server (FORM-25).
/// The field shows the current choice; a click opens its panel — beside the field, the whole screen on a phone — with a search box, and the choices are
/// fetched from <see cref="Source"/> while one types. Posts the chosen value under <see cref="UiField.Name"/> ("" when it was cleared).
/// <para><see cref="Source"/> answers <c>GET {Source}?q={text}&amp;page={n}</c> (n from 1) with <c>{"items":[{"value","name","description"}],"more":true|false}</c> —
/// build it with <see cref="PluginResult.Lookup"/>. The first page replaces the list, "more" adds a button for the next one. An admin page of the plugin is the
/// usual source. What is posted is still a value from the browser: check it like any other input, an offered value proves nothing.</para>
/// </summary>
/// <param name="Name">Field name.</param>
/// <param name="Label">Label.</param>
public sealed record UiLookup(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The chosen value ("" = none).</summary>
    public string Value { get; init; } = "";
    /// <summary>The text of the chosen value, shown in the field before anything was asked. Empty: the label of a <see cref="Pinned"/> choice with that value.</summary>
    public string Display { get; init; } = "";
    /// <summary>The local address that answers the search (see above).</summary>
    public string Source { get; init; } = "";
    /// <summary>The field's text while nothing is chosen (a field that is not <see cref="UiField.Required"/> can be cleared back to it).</summary>
    public string? Placeholder { get; init; }
    /// <summary>Not shown: MatUi's search field has its own wording. Kept for plugins built against the first version of this field.</summary>
    public string? SearchPlaceholder { get; init; }
    /// <summary>Choices written into the field before the first answer. MatUi keeps only the chosen one once the source answered, so a choice that must
    /// always be offered belongs into the source's first page; "nothing" is better a <see cref="Placeholder"/> (the field can be cleared).</summary>
    public IReadOnlyList<UiOption> Pinned { get; init; } = Array.Empty<UiOption>();
    /// <summary>Choosing sends the surrounding form at once — a row's own "assign" form then needs no OK button.</summary>
    public bool AutoSubmit { get; init; }
}

/// <summary>One answer of a <see cref="UiLookup"/>'s search.</summary>
/// <param name="Value">What is posted when it is chosen.</param>
/// <param name="Label">The text shown (and put into the field).</param>
public sealed record UiLookupItem(string Value, string Label)
{
    /// <summary>A greyed second line (a date, an address).</summary>
    public string? Hint { get; init; }
    /// <summary>Not shown: MatUi's list from a source has no groups. Put what matters into <see cref="Hint"/>.</summary>
    public string? Group { get; init; }
}

/// <summary>What a cell of a <see cref="UiRowEditor"/> holds.</summary>
public enum UiRowCell
{
    /// <summary>One line of text.</summary>
    Text,
    /// <summary>A number or an amount (typed with comma or point; the plugin reads it).</summary>
    Number,
    /// <summary>A switch; posts "true" when on and nothing when off.</summary>
    Check,
    /// <summary>A picture of the media library: its address in a small field with a preview and a button that opens the picker.</summary>
    Image
}

/// <summary>A column of a <see cref="UiRowEditor"/>.</summary>
/// <param name="Key">The part of the posted name that says which column it is.</param>
/// <param name="Header">The column heading.</param>
public sealed record UiRowColumn(string Key, string Header)
{
    /// <summary>What the cell holds.</summary>
    public UiRowCell Kind { get; init; }
    /// <summary>Greyed hint while empty.</summary>
    public string? Placeholder { get; init; }
    /// <summary>A CSS width such as "8em"; the column shares what is left when null.</summary>
    public string? Width { get; init; }
}

/// <summary>One row of a <see cref="UiRowEditor"/>.</summary>
/// <param name="Id">Whatever identifies the thing the row stands for ("" for a new one); posted back untouched so the plugin knows which row is which.</param>
/// <param name="Values">One value per column, in the columns' order ("true" switches a <see cref="UiRowCell.Check"/> on).</param>
public sealed record UiRowValue(string Id, IReadOnlyList<string> Values);

/// <summary>
/// Rows the user can add to, edit and delete in place (variants, price steps, links): a small table whose cells are fields. It posts <c>{Name}.count</c> and, for each row i,
/// <c>{Name}.{i}.id</c> and <c>{Name}.{i}.{column key}</c> — numbered in the order the rows stand on the screen when the form is sent, so a row added or deleted on the way leaves no gap.
/// </summary>
/// <param name="Name">Field name (the prefix of everything posted).</param>
/// <param name="Label">Label.</param>
public sealed record UiRowEditor(string Name, string Label) : UiField(Name, Label)
{
    /// <summary>The columns.</summary>
    public IReadOnlyList<UiRowColumn> Columns { get; init; } = Array.Empty<UiRowColumn>();
    /// <summary>The rows as they are now.</summary>
    public IReadOnlyList<UiRowValue> Rows { get; init; } = Array.Empty<UiRowValue>();
    /// <summary>The text of the button that adds a row.</summary>
    public string AddLabel { get; init; } = "+";
    /// <summary>Shown while there is no row.</summary>
    public string? EmptyText { get; init; }
    /// <summary>No more rows than this can be added.</summary>
    public int MaxRows { get; init; } = 100;
}

/// <summary>A column of a <see cref="UiTable"/>.</summary>
/// <param name="Header">The heading.</param>
public sealed record UiColumn(string Header)
{
    /// <summary>Right-aligned (numbers, money).</summary>
    public bool Right { get; init; }
    /// <summary>The cells carry actions: no wrapping, narrow.</summary>
    public bool Actions { get; init; }
    /// <summary>Shown on a phone too (the default). False keeps a column that is only a detail (a number, a date of record, a counter) out of the
    /// card a row becomes on a phone, so the card holds what one decides by. Ask for it in a <c>NoInlining</c> helper that catches
    /// <c>MissingMethodException</c> when the plugin must still run on a host before this property.</summary>
    public bool Phone { get; init; } = true;
}

/// <summary>A row of a <see cref="UiTable"/>.</summary>
/// <param name="Cells">One component per column.</param>
public sealed record UiTableRow(IReadOnlyList<UiNode> Cells)
{
    /// <summary>The text the live search matches against; the cells' own text when null.</summary>
    public string? Search { get; init; }
    /// <summary>Space-separated words the table's <see cref="UiTable.Filter"/> selects by ("active", "sale").</summary>
    public string? Tags { get; init; }
}

/// <summary>A drop-down above a table that shows only the rows carrying the chosen value among their <see cref="UiTableRow.Tags"/>; an empty value shows all.</summary>
/// <param name="Label">What the control is for (read aloud).</param>
/// <param name="Options">Value and text of each choice; the first should have an empty value ("All").</param>
public sealed record UiListFilter(string Label, IReadOnlyList<(string Value, string Text)> Options)
{
    /// <summary>The value chosen when the page opens (a link such as "orders waiting to be shipped" lands on a list that is already filtered); empty = all.</summary>
    public string? Selected { get; init; }
}

/// <summary>A table with optional live search and paging in the browser.</summary>
/// <param name="Columns">The columns.</param>
/// <param name="Rows">The rows.</param>
public sealed record UiTable(IReadOnlyList<UiColumn> Columns, IReadOnlyList<UiTableRow> Rows) : UiNode
{
    /// <summary>Shows a search box with this placeholder.</summary>
    public string? SearchPlaceholder { get; init; }
    /// <summary>Rows per page; 0 = all on one page.</summary>
    public int PageSize { get; init; }
    /// <summary>What to say when there are no rows (the header stays).</summary>
    public string EmptyText { get; init; } = "";
    /// <summary>A filter next to the search box.</summary>
    public UiListFilter? Filter { get; init; }
    /// <summary>The list's actions — "New …" — shown BELOW it, where the admin's own lists put them.</summary>
    public IReadOnlyList<UiNode> Below { get; init; } = Array.Empty<UiNode>();
}

/// <summary>One tab of a <see cref="UiTabs"/>.</summary>
/// <param name="Label">The text.</param>
/// <param name="Href">Where it leads.</param>
/// <param name="Active">The current one.</param>
public sealed record UiTab(string Label, string Href, bool Active = false);

/// <summary>A tab bar for switching between views of one screen (the section's own tabs are drawn by the host).</summary>
/// <param name="Tabs">The tabs.</param>
public sealed record UiTabs(IReadOnlyList<UiTab> Tabs) : UiNode;

/// <summary>Links to other pages of a server-side list.</summary>
/// <param name="Page">The current page, from 1.</param>
/// <param name="Pages">The number of pages.</param>
/// <param name="HrefTemplate">The target with <c>{0}</c> for the page number, e.g. <c>?page={0}</c>.</param>
public sealed record UiPager(int Page, int Pages, string HrefTemplate) : UiNode;
