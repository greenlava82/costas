// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ft8Client.App.Localization;

namespace Ft8Client.App.Tests;

public partial class LocalizationTests
{
    private static readonly string AppSource = Path.Combine(TestPaths.RepoRoot, "src", "Ft8Client.App");

    public static TheoryData<string> Translated => new(UiLanguage.All.Where(l => l != UiLanguage.English).Select(l => l.Code));

    [Theory]
    [MemberData(nameof(Translated))]
    public void Load_EachLanguage_TranslatesEveryTextTheAppShows(string code)
    {
        var texts = Load(code).Texts;
        var missing = UsedTexts().Where(t => !texts.TryGetValue(t, out var v) || string.IsNullOrWhiteSpace(v)).Order(StringComparer.Ordinal).ToList();
        missing.Should().BeEmpty("every text the app shows needs a {0} translation (run scripts/i18n.py missing {0})", code);
    }

    [Fact]
    public void Code_LocCalls_PassTheEnglishTextAsALiteral()
    {
        // Loc.F(n == 1 ? "{0} item" : "{0} items", n) hides both texts from the scan above, and Loc.T("a " + "b") hides
        // all but the first piece, so they would never be translated: write one Loc call per whole text instead.
        var hidden = Directory.EnumerateFiles(Path.Combine(TestPaths.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(NotBuildOutput)
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, i, line)))
            .Where(x => Regex.IsMatch(x.line, @"Loc\.[TFN]\([^""()]*\?\s*""") || Regex.IsMatch(x.line, @"Loc\.[TFN]\(""(?:[^""\\]|\\.)*""\s*\+"))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();
        hidden.Should().BeEmpty("the translation scan only sees a text written straight inside Loc.T, Loc.F or Loc.N");
    }

    [Fact]
    public void Code_StaticValues_DoNotHoldTranslatedText()
    {
        // A static field or property built with Loc.T keeps the language that was in use when it was first read, which
        // can be before the operator's choice is loaded: compute the text where it is used, or wrap it in PerLanguage.
        var frozen = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(TestPaths.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories).Where(NotBuildOutput))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in StaticInitializer().Matches(text))
            {
                if (m.Value.Count(c => c == '(') != m.Value.Count(c => c == ')')) continue; // a method's default parameter
                var end = m.Index + m.Length;
                for (var depth = 0; end < text.Length && !(text[end] == ';' && depth <= 0); end++)
                    depth += text[end] is '(' or '[' or '{' ? 1 : text[end] is ')' or ']' or '}' ? -1 : 0;
                // Text made inside a lambda (a converter, PerLanguage) is made each time it is needed.
                var body = text[m.Index..end];
                var lambda = body.IndexOf("=>", StringComparison.Ordinal);
                if (Regex.IsMatch(lambda < 0 ? body : body[..lambda], @"Loc\.[TF]\("))
                    frozen.Add($"{Path.GetFileName(file)}:{text[..m.Index].Count(c => c == '\n') + 1}");
            }
        }
        frozen.Should().BeEmpty("static text is read once, perhaps before the language is chosen");
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Load_EachLanguage_HasNoTextTheAppNoLongerShows(string code)
    {
        var used = UsedTexts();
        Load(code).Texts.Keys.Where(k => !used.Contains(k)).Should().BeEmpty("scripts/i18n.py merge drops texts the app no longer shows");
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Load_EachLanguage_ReadsTheWholeEmbeddedFile(string code)
    {
        var file = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(AppSource, "Localization", code + ".json")))!;
        var loaded = Load(code);
        loaded.Language.Code.Should().Be(code);
        loaded.Texts.Should().HaveCount(file.Count, "the built app carries the file as it is in the repository");
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Get_EachTranslation_KeepsEveryPlaceholder(string code)
    {
        var wrong = new List<string>();
        foreach (var (english, translated) in Load(code).Texts)
        {
            var want = Placeholders(english);
            if (!want.SequenceEqual(Placeholders(translated))) wrong.Add($"{english} -> {translated}");
            else if (want.All(p => NumberedPlaceholder().IsMatch(p)) && want.Count > 0)
            {
                // A composite format must still format: a lost or extra brace would throw when the app fills it in.
                var args = Enumerable.Range(0, 10).Select(i => (object)("x" + i)).ToArray();
                try { _ = string.Format(System.Globalization.CultureInfo.InvariantCulture, translated, args); }
                catch (FormatException) { wrong.Add($"{english} -> {translated} (does not format)"); }
            }
        }
        wrong.Should().BeEmpty("a translation keeps the same {0} values and macro fields as the English");
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Get_EachTranslation_KeepsLeadingAndTrailingSpaces(string code)
    {
        Load(code).Texts.Where(kv => Edge(kv.Key) != Edge(kv.Value)).Select(kv => kv.Key)
            .Should().BeEmpty("texts joined to others keep the spaces that separate them");

        static (bool, bool) Edge(string s) => (s.StartsWith(' '), s.EndsWith(' '));
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Get_EachTranslation_IsNotAnotherTextsEnglish(string code)
    {
        // The language window tests spot English left on screen by looking up each text; a translation that is also a
        // different text's English would look like a miss.
        var texts = Load(code).Texts;
        texts.Values.Distinct().Where(v => texts.TryGetValue(v, out var other) && other != v).Should().BeEmpty();
    }

    [Fact]
    public void Axaml_EveryFile_HasNoPlainEnglishText()
    {
        var plain = new List<string>();
        foreach (var file in Directory.EnumerateFiles(AppSource, "*.axaml", SearchOption.AllDirectories).Where(NotBuildOutput))
        {
            foreach (Match m in AttributeText().Matches(File.ReadAllText(file)))
            {
                var value = WebUtility.HtmlDecode(m.Groups[2].Value);
                if (!value.StartsWith('{') && !KeepEnglish(value)) plain.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}=\"{value}\"");
            }
        }
        plain.Should().BeEmpty("screen text in XAML goes through {l:Tr '...'} (run scripts/i18n.py wrap)");
    }

    [Fact]
    public void Load_English_IsTheSourceText()
    {
        var english = Translations.Load(UiLanguage.English);
        english.Should().BeSameAs(Translations.English);
        english.Get("Clock limit").Should().Be("Clock limit");
    }

    [Fact]
    public void Get_TextWithNoTranslation_ReturnsTheEnglish()
    {
        using var json = new MemoryStream("""{"Clock limit":"Uhrgrenze","Empty":""}"""u8.ToArray());
        var t = Translations.Parse(UiLanguage.German, json);
        t.Get("Clock limit").Should().Be("Uhrgrenze");
        t.Get("Not in the file").Should().Be("Not in the file");
        t.Get("Empty").Should().Be("Empty", "an empty translation is not used");
    }

    [Theory]
    [InlineData("de", "nl", "de")]
    [InlineData("NL", null, "nl")]
    [InlineData(" es ", "de", "es")]
    [InlineData("system", "nl", "nl")]
    [InlineData("system", "fr", "en")]
    [InlineData("system", null, "en")]
    [InlineData(null, "es", "es")]
    [InlineData("xx", "de", "de")]
    [InlineData("en", "de", "en")]
    public void Resolve_SettingAndComputer_PicksTheLanguage(string? setting, string? system, string expected) =>
        UiLanguage.Resolve(setting, system).Code.Should().Be(expected);

    [Theory]
    [InlineData(0x0407, "de")]
    [InlineData(0x0807, "de")]
    [InlineData(0x0409, "en")]
    [InlineData(0x0809, "en")]
    [InlineData(0x0C0A, "es")]
    [InlineData(0x080A, "es")]
    [InlineData(0x0413, "nl")]
    [InlineData(0x0813, "nl")]
    [InlineData(0x040C, null)]
    [InlineData(0x0411, null)]
    public void FromLangId_WindowsLanguage_GivesItsCode(int langId, string? expected) =>
        SystemLanguage.FromLangId(langId).Should().Be(expected);

    [Theory]
    [InlineData("de_DE.UTF-8", null, null, "de")]
    [InlineData(null, "nl_BE.UTF-8", "de_DE.UTF-8", "nl")]
    [InlineData("", "", "es_MX.UTF-8@euro", "es")]
    [InlineData("fr_FR", "de_DE", null, "fr")]
    [InlineData("C.UTF-8", null, "de_DE.UTF-8", null)]
    [InlineData("POSIX", null, null, null)]
    [InlineData(null, null, null, null)]
    public void FromLocale_Variables_FirstSetWins(string? lcAll, string? lcMessages, string? lang, string? expected)
    {
        var vars = new Dictionary<string, string?> { ["LC_ALL"] = lcAll, ["LC_MESSAGES"] = lcMessages, ["LANG"] = lang };
        SystemLanguage.FromLocale(n => vars.GetValueOrDefault(n)).Should().Be(expected);
    }

    [Fact]
    public void Code_ThisComputer_IsNullOrATwoLetterCode()
    {
        var code = SystemLanguage.Code();
        if (code is not null) code.Should().MatchRegex("^[a-z]{2}$");
    }

    [Fact]
    public void All_LanguageChoices_ComputerFirstThenEachByItsOwnName()
    {
        var all = LanguageChoice.All();
        all[0].Setting.Should().Be(UiLanguage.SystemSetting);
        all[0].Name.Should().Be("Same as this computer");
        all.Skip(1).Select(c => (c.Setting, c.Name)).Should().Equal(
            ("en", "English"), ("de", "Deutsch"), ("nl", "Nederlands"), ("es", "Español"));
    }

    [Fact]
    public void All_Languages_OnlyEnglishIsNotMachineTranslated() =>
        UiLanguage.All.Where(l => !l.MachineTranslated).Should().ContainSingle().Which.Should().Be(UiLanguage.English);

    [Fact]
    public void Date_English_UsesEnglishNames() =>
        Loc.Date(new DateTime(2026, 3, 2, 14, 5, 0), "ddd d MMM yyyy HH:mm").Should().Be("Mon 2 Mar 2026 14:05");

    [Fact]
    public void Date_EveryDayAndMonth_HasAName()
    {
        for (var d = new DateTime(2026, 1, 4); d < new DateTime(2027, 1, 4); d = d.AddDays(1))
            Loc.Date(d, "ddd d MMM").Should().MatchRegex(@"^[A-Z][a-z]{2} \d{1,2} [A-Z][a-z]{2}$");
    }

    // The texts the app shows, found the way scripts/i18n.py finds them: {l:Tr '...'} in XAML, Loc.T, Loc.F and Loc.N in the
    // code of every project (Core's Loc feeds the same translations).
    private static HashSet<string> UsedTexts()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(AppSource, "*.axaml", SearchOption.AllDirectories).Where(NotBuildOutput))
        {
            foreach (Match m in TrText().Matches(WebUtility.HtmlDecode(File.ReadAllText(file))))
            {
                var text = Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1");
                used.Add(text.StartsWith("{}", StringComparison.Ordinal) ? text[2..] : text);
            }
        }
        foreach (var file in Directory.EnumerateFiles(Path.Combine(TestPaths.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories).Where(NotBuildOutput))
        {
            foreach (Match m in CodeText().Matches(File.ReadAllText(file)))
                used.Add(JsonSerializer.Deserialize<string>("\"" + m.Groups[1].Value + "\"")!);
        }
        return used;
    }

    private static bool NotBuildOutput(string path)
    {
        var p = path.Replace('\\', '/');
        return !p.Contains("/obj/", StringComparison.Ordinal) && !p.Contains("/bin/", StringComparison.Ordinal);
    }

    private static Translations Load(string code) => Translations.Load(UiLanguage.All.Single(l => l.Code == code));

    private static List<string> Placeholders(string text) =>
        [.. Regex.Matches(text, @"\{[^{}]+\}").Select(m => m.Value).Order(StringComparer.Ordinal)];

    // Mirrors keep_english in scripts/i18n.py: symbols, numbers, short codes, key names and product names.
    private static bool KeepEnglish(string text)
    {
        var t = text.Trim();
        if (!Regex.IsMatch(t, "[A-Za-z]{2}")) return true;
        if (Regex.IsMatch(t, @"^[A-Z0-9./+\-]{1,6}$")) return true;
        if (Regex.IsMatch(t, @"^(Ctrl|Shift|Alt|F\d)[A-Za-z0-9+ …,.\-]*$")) return true;
        return Keep.Contains(t);
    }

    private static readonly HashSet<string> Keep = new(StringComparer.Ordinal)
    {
        "Hz", "MHz", "dB", "Tx", "Esc", "LoTW", "eQSL", "QRZ", "QRZ.com ↗", "Costas", "COSTAS", "Wavelog", "Wavelog ▾",
        "Club Log", "ALL.TXT", "WSJT-X UDP", "MQTT", "Cloudlog", "HRDLog.net", "N3FJP", "DXCC", "F1 … F12", "Up, Down",
        "LoTW ▾", "jt9", "rigctld", "Hamlib", "FLRIG", "TQSL", "POTA", "SOTA", "XXXX-XXXX-XXXX-XXXX",
        "https://log.example.com", "homeassistant.local",
    };

    [GeneratedRegex(@"^[ \t]*(?:(?:public|private|internal|protected|readonly|static|required)\s+)*static\s+(?:readonly\s+)?[^=;\n{]*?(?:\{\s*get;\s*\}\s*)?=(?!>)", RegexOptions.Multiline)]
    private static partial Regex StaticInitializer();

    [GeneratedRegex(@"\{[0-9]+(,[^{}:]*)?(:[^{}]*)?\}")]
    private static partial Regex NumberedPlaceholder();

    [GeneratedRegex(@"(?<![\w.:])(Text|Content|Header|ToolTip\.Tip|Watermark|PlaceholderText|Title|AutomationProperties\.Name|AutomationProperties\.HelpText)=""([^""]*)""")]
    private static partial Regex AttributeText();

    [GeneratedRegex(@"\{l:Tr '((?:[^'\\]|\\.)*)'\}")]
    private static partial Regex TrText();

    [GeneratedRegex(@"Loc\.[TFN]\(\s*""((?:[^""\\]|\\.)*)""")]
    private static partial Regex CodeText();
}
