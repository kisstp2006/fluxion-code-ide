// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Xml;

namespace Fluxion.Code.Tooling.Client;

/// <summary>Something a project lists, with what it says of it in attributes or elements.</summary>
public sealed record ProjectItem(string Include, IReadOnlyDictionary<string, string> Values)
{
    public string? this[string name] => Values.GetValueOrDefault(name);
}

/// <summary>
/// The text of a project, or of a file it takes in, to be changed in places. All else stays as it was written: comments, order, blank lines.
/// What stands under a condition is somebody's own matter, and is neither told nor changed. Line breaks are "\n".
/// </summary>
/// <exception cref="XmlException">The text is no project.</exception>
public sealed class ProjectText
{
    private const string PropertyGroup = "PropertyGroup", ItemGroup = "ItemGroup", Include = "Include", Condition = "Condition", UsualIndentation = "  ", One = "TargetFramework", Several = "TargetFrameworks";
    private Element _root;

    public ProjectText(string text)
    {
        Text = text;
        _root = Read(text);
    }

    public string Text { get; private set; }

    // ---- Properties

    public string? Property(string name) => PropertiesOf(name).LastOrDefault()?.Value.Trim();

    /// <param name="value">Null takes the property out.</param>
    public void SetProperty(string name, string? value)
    {
        var known = PropertiesOf(name).LastOrDefault();
        if (value is null)
        {
            if (known is not null) Remove(known);
        }
        else if (known is { IsEmpty: true }) Replace(known.Start, known.End, $"<{name}>{Escape(value)}</{name}>");
        else if (known is not null) Replace(known.OpenEnd, known.CloseStart, Escape(value));
        else if (Groups(PropertyGroup).FirstOrDefault() is { } group) Append(group, $"<{name}>{Escape(value)}</{name}>");
        else Append(_root, $"<{PropertyGroup}>\n{Unit}<{name}>{Escape(value)}</{name}>\n</{PropertyGroup}>");
    }

    /// <summary>What it is built for, of which there is one property for one and another for several.</summary>
    public string? Frameworks
    {
        get => Property(Several) ?? Property(One);
        set
        {
            var (name, other) = value?.Contains(';') == true ? (Several, One) : (One, Several);
            // The one that is there makes place for the other where it stands.
            if (value is not null && PropertiesOf(name).LastOrDefault() is null && PropertiesOf(other).LastOrDefault() is { } known) Replace(known.Start, known.End, $"<{name}>{Escape(value)}</{name}>");
            else SetProperty(name, value);
            SetProperty(other, null);
        }
    }

    private IEnumerable<Element> PropertiesOf(string name) => Groups(PropertyGroup).SelectMany(group => group.Children).Where(element => Is(element, name) && element[Condition] is null);

    // ---- Items

    public IEnumerable<ProjectItem> Items(string kind) => ItemsOf(kind).Select(static element =>
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in element.Attributes) values[attribute.Name] = attribute.Value;
        foreach (var child in element.Children) values[child.Name] = child.Value.Trim();
        return new ProjectItem(element[Include] ?? string.Empty, values);
    });

    public void AddItem(string kind, string include, params ReadOnlySpan<(string Name, string Value)> values)
    {
        var item = $"<{kind} {Include}=\"{Escape(include)}\"";
        foreach (var (name, value) in values) item += $" {name}=\"{Escape(value)}\"";
        item += " />";
        if (ItemsOf(kind).LastOrDefault() is { } last) Replace(last.End, last.End, $"{Before(last)}{item}");
        else Append(_root, $"<{ItemGroup}>\n{Unit}{item}\n</{ItemGroup}>", isApart: _root.Children.Exists(static child => Is(child, ItemGroup)));
    }

    /// <summary>Takes an item out, and its group where nothing is left in it. Returns whether there was one.</summary>
    public bool RemoveItem(string kind, string include)
    {
        var isFound = false;
        while (ItemsOf(kind).FirstOrDefault(element => Same(element[Include], include)) is { } item)
        {
            isFound = true;
            Remove(item.Parent!.Children.Count == 1 ? item.Parent : item);
        }

        return isFound;
    }

    /// <summary>Changes what is said of an item where it is said, or says it as an attribute. Null takes it out.</summary>
    public bool SetItem(string kind, string include, string name, string? value)
    {
        if (ItemsOf(kind).FirstOrDefault(element => Same(element[Include], include)) is not { } item) return false;
        if (item.Attributes.Find(attribute => Same(attribute.Name, name)) is { } attribute)
        {
            if (value is not null) Replace(attribute.ValueStart, attribute.ValueEnd, Escape(value));
            else Replace(StartOfSpace(attribute.Start), attribute.ValueEnd + 1, string.Empty);
        }
        else if (item.Children.Find(child => Is(child, name)) is { } child)
        {
            if (value is null) Remove(child);
            else Replace(child.OpenEnd, child.CloseStart, Escape(value));
        }
        else if (value is not null)
        {
            var end = item.Attributes.Count > 0 ? item.Attributes[^1].ValueEnd + 1 : item.Start + 1 + item.Name.Length;
            Replace(end, end, $" {name}=\"{Escape(value)}\"");
        }

        return true;
    }

    private IEnumerable<Element> ItemsOf(string kind) => Groups(ItemGroup).SelectMany(group => group.Children).Where(element => Is(element, kind) && element[Condition] is null && element[Include] is not null);

    private IEnumerable<Element> Groups(string kind) => _root.Children.Where(element => Is(element, kind) && element[Condition] is null);

    // ---- The text

    /// <summary>Puts something at the end of an element, laid out as what is in it already.</summary>
    /// <param name="isApart">Whether a blank line goes before it.</param>
    private void Append(Element parent, string text, bool isApart = false)
    {
        var last = parent.Children.LastOrDefault();
        // A group of the project goes after the last one like it, and not below what follows.
        if (parent == _root && text.StartsWith($"<{PropertyGroup}", StringComparison.Ordinal)) last = null;
        if (last is not null)
        {
            var before = Before(last);
            // A comment behind it on the same line is about it.
            var end = Text.IndexOf('\n', last.End) is >= 0 and var line && line < parent.CloseStart && before.Length > 0 ? line : last.End;
            Replace(end, end, $"{(isApart ? "\n" : string.Empty)}{before}{Indented(text, before.TrimStart('\n'))}");
            return;
        }

        var own = Before(parent).TrimStart('\n');
        var content = $"\n{own}{Unit}{Indented(text, own + Unit)}";
        if (!parent.IsEmpty) Replace(parent.OpenEnd, parent.OpenEnd, content);
        else Replace(Text.AsSpan(0, parent.End - 2).TrimEnd().Length, parent.End, $">{content}\n{own}</{parent.Name}>");
    }

    private static string Indented(string text, string by) => text.Replace("\n", "\n" + by, StringComparison.Ordinal);

    /// <summary>Takes an element out, with the line it stands on where it has that for itself.</summary>
    private void Remove(Element element)
    {
        var start = StartOfSpace(element.Start);
        var isAlone = start > 0 && Text.AsSpan(start, element.Start - start).Contains('\n') && (element.End == Text.Length || Text[element.End] == '\n');
        Replace(isAlone ? start : element.Start, element.End, string.Empty);
    }

    private int StartOfSpace(int end) => Text.AsSpan(0, end).TrimEnd().Length;

    /// <summary>The line break and the space before an element, or nothing for one that follows another on its line.</summary>
    private string Before(Element element)
    {
        var line = Text.LastIndexOf('\n', Math.Max(0, element.Start - 1));
        var before = Text.AsSpan(line + 1, element.Start - line - 1);
        return line >= 0 && before.IsWhiteSpace() ? $"\n{before}" : string.Empty;
    }

    /// <summary>What one step to the right is written with.</summary>
    private string Unit => _root.Children.Select(child => Before(child).TrimStart('\n')).FirstOrDefault(static space => space.Length > 0) ?? UsualIndentation;

    private void Replace(int start, int end, string text)
    {
        Text = $"{Text.AsSpan(0, start)}{text}{Text.AsSpan(end)}";
        _root = Read(Text);
    }

    private static string Escape(string value) => value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

    private static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static bool Is(Element element, string name) => Same(element.Name, name);

    // ---- Where everything stands

    private sealed record Attribute(string Name, string Value, int Start, int ValueStart, int ValueEnd);

    /// <param name="OpenEnd">Behind the element's first tag.</param>
    private sealed record Element(string Name, Element? Parent, int Start, int OpenEnd, bool IsEmpty, List<Attribute> Attributes)
    {
        public List<Element> Children { get; } = [];
        public string Value { get; set; } = string.Empty;
        /// <summary>Where the last tag starts, and behind it. An element of one tag has no other.</summary>
        public int CloseStart { get; set; } = OpenEnd;
        public int End { get; set; } = OpenEnd;
        public string? this[string name] => Attributes.Find(attribute => Same(attribute.Name, name))?.Value;
    }

    private static Element Read(string text)
    {
        List<int> lines = [0];
        for (var at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1)) lines.Add(at + 1);
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var place = (IXmlLineInfo)reader;
        Element? root = null, open = null;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    var (name, start, isEmpty) = (reader.Name, Position() - 1, reader.IsEmptyElement);
                    var attributes = new List<Attribute>();
                    while (reader.MoveToNextAttribute())
                    {
                        var from = Position();
                        var quote = text.AsSpan(from).IndexOfAny('"', '\'') + from;
                        attributes.Add(new Attribute(reader.Name, reader.Value, from, quote + 1, text.IndexOf(text[quote], quote + 1)));
                    }

                    var end = text.IndexOf('>', attributes.Count > 0 ? attributes[^1].ValueEnd : start) + 1;
                    var element = new Element(name, open, start, end, isEmpty, attributes);
                    open?.Children.Add(element);
                    root ??= element;
                    if (!isEmpty) open = element;
                    break;
                case XmlNodeType.EndElement:
                    open!.CloseStart = Position() - 2;
                    open.End = text.IndexOf('>', open.CloseStart) + 1;
                    open = open.Parent;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA when open is not null:
                    open.Value += reader.Value;
                    break;
            }
        }

        return root!;

        int Position() => lines[place.LineNumber - 1] + place.LinePosition - 1;
    }
}
