using System.Text.RegularExpressions;
using RHI.Desktop.Localization;

namespace RHI.Core.Tests;

/// <summary>
/// Review m5 (#79): every localisation key the desktop code or XAML asks for exists in the tables the service serves
/// (checked through <see cref="UiLocalizationService.Keys"/>, which reads the language files, #328), and every key
/// in them is asked for.
/// </summary>
public sealed class LocalizationKeyUsageTests
{
    // Key literals as the code writes them: T("Vm.X"), TF(...), Text/Format(...), and keys handed on as arguments
    // (TryPersist(..., "Ui.WhatGameLibrary")). The prefixes come from the tables themselves, so a new key family
    // (Scan.*) is checked as soon as it exists.
    private static readonly Regex KeyLiteral = new("\"((?:" + string.Join("|", KeyPrefixes()) + ")\\.[A-Za-z0-9_]+)\"");

    private static IEnumerable<string> KeyPrefixes()
        => UiLocalizationService.Keys.Where(k => k.Contains('.')).Select(k => k[..k.IndexOf('.')]).Distinct(StringComparer.Ordinal)
            .Select(Regex.Escape);
    private static readonly Regex XamlResource = new(@"DynamicResource\s+([A-Za-z0-9_.]+)");
    // {l:T Win.Key} (TExtension): dialog texts read once when the dialog opens.
    private static readonly Regex XamlText = new(@"\{l:T\s+(?:Key=)?([A-Za-z0-9_.]+)\s*\}");
    private static readonly Regex XamlDefinedKey = new("x:Key=\"([^\"]+)\"");

    [Fact]
    public void EveryKeyUsedInCodeOrXaml_ExistsInTheTables()
    {
        var desktop = RepoFiles.PathOf("src", "RHI.Desktop");
        var known = UiLocalizationService.Keys.ToHashSet(StringComparer.Ordinal);
        var missing = new List<string>();

        var code = SourceFiles(desktop, "*.cs").Where(f => !f.EndsWith("SharedKeys.cs", StringComparison.Ordinal)).ToList();
        foreach (var file in code)
            foreach (Match m in KeyLiteral.Matches(File.ReadAllText(file)))
                if (!known.Contains(m.Groups[1].Value)) missing.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}");

        var xaml = SourceFiles(desktop, "*.axaml").ToList();
        var styleKeys = xaml.SelectMany(f => XamlDefinedKey.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
        styleKeys.UnionWith(RHI.Desktop.Theming.ThemeResources.Defaults.Select(d => d.Key)); // #301: the theme brushes, put in at start-up
        foreach (var file in xaml)
            foreach (Match m in XamlResource.Matches(File.ReadAllText(file)))
                if (!known.Contains(m.Groups[1].Value) && !styleKeys.Contains(m.Groups[1].Value))
                    missing.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}");
        var xamlTexts = 0;
        foreach (var file in xaml)
            foreach (Match m in XamlText.Matches(File.ReadAllText(file)))
            {
                xamlTexts++;
                if (!known.Contains(m.Groups[1].Value)) missing.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}");
            }

        Assert.True(xamlTexts > 0, "no {l:T …} texts found in the AXAML");
        Assert.True(code.Count > 10 && xaml.Count > 0, "desktop sources not found");
        Assert.Empty(missing);
    }

    private static IEnumerable<string> SourceFiles(string root, string pattern)
        => Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

}
