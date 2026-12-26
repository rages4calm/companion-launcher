using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

/// <summary>The launcher's own language (0.22.0): which one it starts in, its picker, and changing it while open.</summary>
public sealed partial class CompanionView
{
    /// <summary>Sets the words of the controls that stay when the page changes; run again for another language.</summary>
    readonly List<Action> words = new();
    /// <summary>The release named on the Updates link, or null.</summary>
    string? announced;
    bool changingLanguage;
    readonly List<ComboBox> languagePickers = new();

    void StartLanguage()
    {
        var definition = controller.Adapter.Definition;
        UiLanguages.Use(UiLanguages.Choose(LauncherPreferences.Load(PreferencesFolder).Language, definition), definition);
    }

    void Live(Action set) { set(); words.Add(set); }

    string UpdatesTitle() => announced is { } version ? TrF($"Updates · {version}") : Tr("Updates");

    /// <summary>The pages this game has and their names in the language in use, in the order they are listed.</summary>
    void FillPages()
    {
        pages.Clear();
        pages.Add("play", Tr("Play"));
        foreach (var section in SectionPages()) pages.Add("section:" + section, GameText(section));
        AddExtensionPages();
        if (controller.Definition.HasSetup) pages.Add("setup", Tr("Game setup"));
        if (controller.Definition.HasAchievements) pages.Add("achievements", Tr("Achievements"));
        if (updates is not null) pages.Add("updates", Tr("Updates"));
        if (library.Count > 0) pages.Add("library", Tr("Manual & extras"));
        if (controller.Adapter is IGameCredits) pages.Add("credits", Tr("Credits"));
    }

    sealed record LanguageItem(string Code, string Name) { public override string ToString() => Name; }

    /// <summary>Every language by its own name, so it can be found from any other.</summary>
    ComboBox LanguagePicker(string name)
    {
        var items = UiLanguages.Available(controller.Adapter.Definition).Select(language => new LanguageItem(language.Code, language.Name)).ToArray();
        var picker = new ComboBox { Name = name, ItemsSource = items, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 40 };
        picker.SelectedIndex = Math.Max(0, Array.FindIndex(items, item => string.Equals(item.Code, UiText.Code, StringComparison.OrdinalIgnoreCase)));
        AutomationProperties.SetName(picker, Tr("Launcher language"));
        picker.SelectionChanged += (_, _) =>
        {
            if (changingLanguage || picker.SelectedItem is not LanguageItem item || string.Equals(item.Code, UiText.Code, StringComparison.OrdinalIgnoreCase)) return;
            preferences = preferences with { Language = item.Code };
            if (!silent) preferences.Save(PreferencesFolder);
            // After the list has closed: the picker itself may be on the page that is filled again.
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowLanguage(item.Code));
        };
        languagePickers.Add(picker);
        return picker;
    }

    /// <summary>The narrow layout has no sidebar, so there the picker closes the Play page.</summary>
    void AddCompactLanguage()
    {
        var row = new StackPanel { Name = "play.language-row", Spacing = 6, IsVisible = compactVersion?.IsVisible ?? false, Margin = new global::Avalonia.Thickness(0, 16, 0, 0) };
        row.Children.Add(Text(Tr("Launcher language"), 13, muted));
        row.Children.Add(LanguagePicker("play.language"));
        compactLanguage = row;
        page.Children.Add(row);
    }
    Control? compactLanguage;

    /// <summary>Shows everything in this language, on the page that is open.</summary>
    internal void ShowLanguage(string code)
    {
        FlushPendingEdit();
        UiLanguages.Use(code, controller.Adapter.Definition);
        changingLanguage = true;
        languagePickers.RemoveAll(picker => picker.Name == "play.language");   // the page makes a new one
        foreach (var picker in languagePickers)
        {
            AutomationProperties.SetName(picker, Tr("Launcher language"));
            picker.SelectedIndex = Math.Max(0, picker.Items.OfType<LanguageItem>().ToList().FindIndex(item => string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase)));
        }
        changingLanguage = false;
        FillPages();
        var here = current;
        foreach (var set in words) set();
        Navigate(here);
        Notify(Tr("Changes save as soon as you make them."));
    }
}
