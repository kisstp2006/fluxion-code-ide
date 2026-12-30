// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Setting the program up in several ways, each under a name.</summary>
public sealed partial class Workbench
{
    private ProfileStore? _profiles;

    /// <summary>The profile that was taken up last since the start.</summary>
    internal string Profile { get; private set; } = ProfileStore.Default;

    private void AddProfileCommands()
    {
        _profiles = _data.UserDirectory is { } folder ? new ProfileStore(folder) : null;
        var isReady = () => _profiles is not null && !_settings.IsHeld;
        _commands.Add("profile.pick", PickProfile, isReady);
        _commands.Add("profile.save", SaveAsProfile, isReady);
        _commands.Add("profile.export", ExportProfile, isReady);
        _commands.Add("profile.import", () => RequestDialog(DialogPurpose.Profile, ImportProfile), isReady);
        _commands.Add("profile.delete", PickProfileToDelete, isReady);
    }

    private string ProfileTitle(string profile) => ProfileStore.IsDefault(profile) ? Word("profile.default") : profile;

    /// <summary>Offers the profiles, and below them what can be done with them.</summary>
    private void PickProfile() => InBackground(() => (Names: _profiles!.Names(), _profiles.Active), found =>
        PickFrom("quick.profiles", found.Names.Select(static name => (Name: name, Command: string.Empty)).Concat(_layout.ProfileCommands.Select(static command => (Name: string.Empty, Command: command))),
            choice => choice.Name.Length > 0 ? (ProfileTitle(choice.Name), string.Empty) : (Word(choice.Command), KeysOf(choice.Command)), choice => choice.Name == found.Active, choice =>
            {
                if (choice.Name.Length == 0) _commands.TryRun(choice.Command);
                else if (choice.Name != found.Active) UseProfile(choice.Name);
            }));

    private void SaveAsProfile() => InBackground(_profiles!.Names, names =>
        AskForText(Word("profile.save"), Word("profile.saveHint"), string.Empty, "dialog.save", name => names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) ? "dialog.taken" : CheckName(_data.UserDirectory!, name.Trim() + ProfileStore.Extension, string.Empty) ?? (name.Trim().Length == 0 ? "dialog.badName" : null),
            name => ChangeProfile(name, layout =>
            {
                _profiles!.Create(name, layout);
                return layout;
            })));

    private void UseProfile(string name) => ChangeProfile(name, layout => _profiles!.Switch(name, layout));

    /// <summary>Has the files of the profile in use changed in the background, and takes them up.</summary>
    /// <param name="change">Gets where the bars are, and tells where they are to be.</param>
    private void ChangeProfile(string name, Func<SavedLayout, SavedLayout> change)
    {
        var layout = SessionNow().LayoutOnly();
        // A setting changed meanwhile would be written over the other profile's.
        _settings.IsHeld = true;
        InBackground(() => (Layout: change(layout), Macros: MacroList.Load(_data.UserFile(MacroList.FileName))), fresh =>
        {
            _settings.IsHeld = false;
            _settings.Reload();
            TakeMacros(fresh.Macros);
            if (fresh.Layout != layout) RestoreLayout(fresh.Layout);
            Profile = name;
            CheckDisk(path => IsWithin(path, _data.UserDirectory!));
            TellProblems();
            Notify(Tones.Good, "note.profile", ProfileTitle(name));
        }, error =>
        {
            _settings.IsHeld = false;
            TellOfProfile(error);
        });
    }

    private void ExportProfile() => InBackground(() => _profiles!.Active, name =>
        AskForPath(Word("profile.export"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), name + ProfileStore.Extension), "dialog.save", path =>
        {
            var layout = SessionNow().LayoutOnly();
            InBackground(() =>
            {
                _profiles!.Export(path, layout);
                return path;
            }, kept => Notify(Tones.Good, "note.profileExported", kept));
        }));

    internal void ImportProfile(string path) => InBackground(() => _profiles!.Import(path), name =>
        Ask(new Question(_locale.Format("profile.useTitle", name), Word("profile.useHint"), [new Answer("profile.use", () => UseProfile(name), IsPrimary: true)])), TellOfProfile);

    private void TellOfProfile(Exception error)
    {
        if (error is InvalidDataException) Notify(Tones.Bad, "note.noProfile", error.Message);
        else Notify(Tones.Bad, "note.failed", error.Message);
    }

    private void PickProfileToDelete() => InBackground(() => _profiles!.Names().Where(name => !ProfileStore.IsDefault(name) && name != _profiles.Active).ToArray(), names =>
    {
        if (names.Length == 0) Notify(Tones.Plain, "note.noOtherProfiles");
        else PickFrom("quick.deleteProfile", names, static name => (name, string.Empty), static _ => false, name =>
            Ask(new Question(_locale.Format("dialog.deleteTitle", name), Word("dialog.deleteHint"), [new Answer("dialog.delete", () => InBackground(() =>
            {
                _options.Trash(_profiles!.FileOf(name));
                return name;
            }, static _ => { }), IsDanger: true)])));
    });
}
