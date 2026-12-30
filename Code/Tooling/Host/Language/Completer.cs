// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.Text;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>What can be written at a place. An entry's edits are worked out when it is accepted, and not before.</summary>
internal sealed class Completer
{
    private const int MostItems = 1000;
    /// <summary>How many lists can still be accepted from: a newer one may be asked for while an entry is picked.</summary>
    private const int KeptLists = 4;
    private const string InsertionText = "InsertionText";
    private readonly Lock _gate = new();
    private readonly Queue<Listed> _lists = new();

    private sealed record Listed(long Id, Document Document, TextSpan Span, CompletionItem[] Items);

    public async Task<CodeCompletionList?> ListAsync(Document document, int position, long id, CancellationToken stop)
    {
        if (CompletionService.GetService(document) is not { } service) return null;
        var list = await service.GetCompletionsAsync(document, position, cancellationToken: stop).ConfigureAwait(false);
        if (list is null) return null;
        var text = await document.GetTextAsync(stop).ConfigureAwait(false);
        var word = text.ToString(TextSpan.FromBounds(list.Span.Start, Math.Max(list.Span.Start, position)));
        var fitting = list.ItemsList.Where(item => Fits(item.FilterText, word))
            // What needs an import comes after what is at hand.
            .OrderBy(NeedsImport).ThenBy(item => RankOf(item.FilterText, word)).Take(MostItems + 1).ToArray();
        if (fitting.Length == 0) return null;

        var items = fitting.Take(MostItems).ToArray();
        lock (_gate)
        {
            _lists.Enqueue(new Listed(id, document, list.Span, items));
            if (_lists.Count > KeptLists) _lists.Dequeue();
        }

        return new CodeCompletionList(list.Span.Start, list.Span.Length, fitting.Length > MostItems,
        [
            .. items.Select((item, index) => new CodeCompletion(index, item.DisplayText + item.DisplayTextSuffix, item.Tags.FirstOrDefault() ?? string.Empty,
                item.IsComplexTextEdit || NeedsImport(item) ? null : item.Properties.GetValueOrDefault(InsertionText) ?? item.DisplayText,
                NeedsImport(item) ? item.InlineDescription : null)),
        ]);
    }

    /// <summary>The edits of an entry, for the text as it is now: the word may have grown since the list was made.</summary>
    public async Task<(CodeEdit[] Edits, int? Caret)> AcceptAsync(Document document, long list, int item, CancellationToken stop)
    {
        Listed? listed;
        lock (_gate) listed = _lists.FirstOrDefault(known => known.Id == list);
        if (listed is null || item < 0 || item >= listed.Items.Length) return ([], null);
        var text = await document.GetTextAsync(stop).ConfigureAwait(false);
        var grown = text.Length - (await listed.Document.GetTextAsync(stop).ConfigureAwait(false)).Length;

        var change = await CompletionService.GetService(listed.Document)!.GetChangeAsync(listed.Document, OwnItem(listed, item), cancellationToken: stop).ConfigureAwait(false);
        var edits = change.TextChanges.Select(edit =>
        {
            var isWord = edit.Span.Start <= listed.Span.Start && edit.Span.End >= listed.Span.End;
            var start = edit.Span.Start + (!isWord && edit.Span.Start >= listed.Span.End ? grown : 0);
            return new CodeEdit(start, Math.Max(0, edit.Span.Length + (isWord ? grown : 0)), (edit.NewText ?? string.Empty).ReplaceLineEndings("\n"));
        }).ToArray();
        return (edits, change.NewPosition);
    }

    /// <summary>An entry with the place of its own list. The same object is in the lists made since, and each of them gave it another place.</summary>
    private static CompletionItem OwnItem(Listed listed, int item)
    {
        var copy = listed.Items[item].WithTags([.. listed.Items[item].Tags]);
        // Making a list is what gives an entry its place.
        return CompletionList.Create(listed.Span, [copy]).ItemsList[0];
    }

    private static bool Fits(string text, string word)
    {
        if (word.Length == 0 || text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        var next = 0;
        foreach (var character in text)
            if (char.ToUpperInvariant(character) == char.ToUpperInvariant(word[next]) && ++next == word.Length) return true;
        return false;
    }

    private static int RankOf(string text, string word) => text.StartsWith(word, StringComparison.Ordinal) ? 0
        : text.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? 1 : text.Contains(word, StringComparison.OrdinalIgnoreCase) ? 2 : 3;

    /// <summary>A type of a namespace the file does not name tells which one, and names it when it is accepted.</summary>
    private static bool NeedsImport(CompletionItem item) => item.InlineDescription.Length > 0;
}
