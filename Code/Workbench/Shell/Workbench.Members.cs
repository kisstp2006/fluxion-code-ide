// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Steps within the open file, from member to member and from problem to problem, and from a type to its tests.</summary>
public sealed partial class Workbench
{
    private (DocumentTab Tab, long Revision, List<Member> Members)? _membersOf;
    /// <summary>The problem whose message is shown.</summary>
    private ProblemRow? _shownProblem;
    private CancellationTokenSource? _testStop;

    private void AddMemberCommands()
    {
        _commands.Add("go.nextMember", () => StepMember(static (members, line) => Members.Next(members, line)), () => IsEditorShown);
        _commands.Add("go.previousMember", () => StepMember(static (members, line) => Members.Previous(members, line)), () => IsEditorShown);
        _commands.Add("go.enclosing", () => StepMember(static (members, line) => Members.Around(members, line)), () => IsEditorShown);
        _commands.Add("go.nextProblem", () => StepProblem(1), () => IsEditorShown);
        _commands.Add("go.previousProblem", () => StepProblem(-1), () => IsEditorShown);
        _commands.Add("go.test", GoToTest, () => IsEditorShown && _host is not null && ActiveTab is { Language.TestNames.Length: > 0 });
    }

    /// <summary>What a file declares. It is read again when the text is another one.</summary>
    private List<Member> MembersOf(DocumentTab tab)
    {
        if (_membersOf is { } known && known.Tab == tab && known.Revision == tab.Document.Revision) return known.Members;
        var rules = RulesOf(tab);
        var members = Members.Read(tab.Document.Buffer, rules.Language, rules.IndentationWidth);
        _membersOf = (tab, tab.Document.Revision, members);
        return members;
    }

    private void StepMember(Func<List<Member>, int, Member?> find)
    {
        var tab = ActiveTab!;
        if (find(MembersOf(tab), tab.Document.Buffer.LineAt(tab.Document.Buffer.Caret)) is not { } member) return;
        _editor.Code.Show(member.Name, member.Name);
        _editor.WakeCaret();
    }

    private void StepProblem(int by)
    {
        var document = ActiveTab!.Document;
        var rows = _problems.Where(row => row.Problem is { Severity: ProblemSeverity.Error or ProblemSeverity.Warning, Location: { } at } && at.Path.Equals(document.Path, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static row => row.Problem.Location!.Line).ThenBy(static row => row.Problem.Location!.Column).ToArray();
        if (rows.Length == 0)
        {
            Notify(Tones.Good, "note.noProblems");
            return;
        }

        var caret = document.Buffer.Caret;
        // Of several at one place each has its turn.
        var index = _editor.Code.Note is not null && Array.IndexOf(rows, _shownProblem) is >= 0 and var shown && OffsetOf(rows[shown]) == caret ? shown + by
            : by > 0 ? Array.FindIndex(rows, row => OffsetOf(row) >= caret) : Array.FindLastIndex(rows, row => OffsetOf(row) < caret);
        index = index < 0 ? by > 0 ? 0 : rows.Length - 1 : index % rows.Length;
        _shownProblem = rows[index];
        var problem = _shownProblem.Problem;
        _editor.Code.Show(OffsetOf(_shownProblem), OffsetOf(_shownProblem));
        _editor.Code.ShowNote($"{problem.Code}: {problem.Message}", problem.Severity == ProblemSeverity.Error ? MarkKind.Error : MarkKind.Warning);
        _editor.WakeCaret();

        int OffsetOf(ProblemRow row) => document.OffsetAt(row.Problem.Location!.Line, row.Problem.Location.Column);
    }

    /// <summary>Goes from a type to what tests it, or from a test to what it tests.</summary>
    private void GoToTest()
    {
        if (_host is not { } host || ActiveTab is not { } tab) return;
        ClearLanguagePopup();
        var stop = Renew(ref _testStop, host.Token);
        _ = AskHost(host, CaptureRequest(LanguageOperation.Tests, tab.Document.Path) with { Names = tab.Language!.TestNames }, reply =>
        {
            if (stop.IsCancellationRequested || ActiveTab != tab) return;
            if (reply.Symbols.Length == 0) Notify(Tones.Plain, "note.noTests");
            else if (reply.Symbols is [var only]) NavigateTo(only.Location);
            else PickFrom("quick.tests", reply.Symbols, symbol => (symbol.Name, ShownFolderOf(symbol.Location.Path)), static _ => false, symbol => NavigateTo(symbol.Location));
        }, stop);
    }
}
