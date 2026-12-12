using System.Reflection;
using System.Windows;
using CrdlGui.Converters;
using CrdlGui.Models;
using CrdlGui.Services;
using CrdlGui.ViewModels;
using Xunit;

namespace CrdlGui.Tests;

[Collection("WpfApp")]
public sealed class ModelAndUiServiceTests
{
    [Fact]
    public void Loc_EnAndViDictionariesHaveIdenticalKeysAndNonEmptyValues()
    {
        var enField = typeof(Loc).GetField("En", BindingFlags.Static | BindingFlags.NonPublic);
        var viField = typeof(Loc).GetField("Vi", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(enField);
        Assert.NotNull(viField);

        var en = Assert.IsType<Dictionary<string, string>>(enField!.GetValue(null));
        var vi = Assert.IsType<Dictionary<string, string>>(viField!.GetValue(null));

        var missingInVi = en.Keys.Except(vi.Keys).ToList();
        var missingInEn = vi.Keys.Except(en.Keys).ToList();
        Assert.Empty(missingInVi);
        Assert.Empty(missingInEn);

        foreach (var (k, v) in en)
            Assert.False(string.IsNullOrWhiteSpace(v), $"Empty EN value for key {k}");
        foreach (var (k, v) in vi)
            Assert.False(string.IsNullOrWhiteSpace(v), $"Empty VI value for key {k}");
    }

    [Fact]
    public void Loc_NormalizeAndLanguageSwitching_RaisesPropertyAndEventNotifications()
    {
        var prev = Loc.Instance.CurrentLanguage;
        try
        {
            Assert.Equal("vi", Loc.Normalize("  VI "));
            Assert.Equal("en", Loc.Normalize("fr"));
            Assert.Equal("en", Loc.Normalize(null));

            Loc.Instance.CurrentLanguage = "en";
            var changedProps = new List<string?>();
            var eventFired = 0;

            void OnProp(object? s, System.ComponentModel.PropertyChangedEventArgs e) => changedProps.Add(e.PropertyName);
            void OnLang(object? s, EventArgs e) => eventFired++;

            Loc.Instance.PropertyChanged += OnProp;
            Loc.Instance.LanguageChanged += OnLang;
            try
            {
                Loc.Instance.CurrentLanguage = "vi";
                Assert.True(Loc.Instance.IsVietnamese);
                Assert.False(Loc.Instance.IsEnglish);
                Assert.Equal(1, eventFired);
                Assert.Contains("Item[]", changedProps);
                Assert.Contains("crdl.exe · thiếu", Loc.Instance["Backend.ChipMissing"]);
            }
            finally
            {
                Loc.Instance.PropertyChanged -= OnProp;
                Loc.Instance.LanguageChanged -= OnLang;
            }
        }
        finally
        {
            Loc.Instance.CurrentLanguage = prev;
        }
    }

    [Fact]
    public void EpisodeRow_StateAndErrorDisplay_BehavesCorrectly()
    {
        var row = new EpisodeRow
        {
            Id = "GEP1",
            Season = 1,
            Episode = 3,
            Title = "Killing Magic",
            Url = "https://www.crunchyroll.com/watch/GEP1/killing-magic",
            Detail = "video 62%"
        };

        Assert.Equal("S01E03", row.Code);
        Assert.Equal("S01E03  Killing Magic", row.Display);
        Assert.Equal("·", row.Glyph);
        Assert.Equal("video 62%", row.DetailDisplay);

        row.State = EpisodeState.Running;
        Assert.Equal("▶", row.Glyph);

        row.Error = "no subscription";
        row.State = EpisodeState.Failed;
        Assert.Equal("✗", row.Glyph);
        Assert.Equal("no subscription", row.DetailDisplay);

        row.Detail = "late event";
        Assert.Equal("no subscription", row.DetailDisplay);
    }

    [Fact]
    public void SeasonEntry_ComboDisplay_ReflectsSelectionCounts()
    {
        var s = new SeasonEntry { Id = "S1", SeasonNumber = 2, SeriesId = "SER1" };
        Assert.Equal("Season 2", s.Display);
        Assert.Equal("Season 2", s.ComboDisplay);

        s.EpisodeCount = 12;
        s.SelectedCount = 4;
        Assert.Equal("Season 2  [4/12]", s.ComboDisplay);
    }

    [Fact]
    public void LocaleList_OrdersPreferredLocalesFirst()
    {
        var list = new LocaleList();
        list.Reset(new[] { "fr-FR", "en-US", "ja-JP", "vi-VN" }, new[] { "ja-JP", "en-US" });

        Assert.Equal("ja-JP", list.Items[0].Code);
        Assert.Equal("en-US", list.Items[1].Code);
    }

    [Fact]
    public void OkFailBrushConverter_MapsBoolAndFallsBackSafely()
    {
        var conv = new OkFailBrushConverter();
        Assert.NotNull(conv.Convert(true, typeof(object), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(conv.Convert(false, typeof(object), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Throws<NotSupportedException>(() =>
            conv.ConvertBack(null!, typeof(bool), null!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void MainViewModel_LiveLicenseGuard_AndCapabilitySwitching_WorkCleanly()
    {
        var prevLang = Loc.Instance.CurrentLanguage;
        var vm = new MainViewModel();
        try
        {
            var applyMethod = typeof(MainViewModel).GetMethod("ApplyCapabilities", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(applyMethod);

            // Simulate upstream 1.6.0 (no --check-license)
            var legacyCaps = CrdlCapabilities.ParseHelpOutput("  -file string\n  -url string\n", exitCode: 2, @"C:\tools\crdl.exe");
            applyMethod!.Invoke(vm, new object?[] { legacyCaps, @"C:\tools\crdl.exe", @"C:\tools\ffmpeg.exe" });

            Assert.True(vm.ToolchainReady);
            Assert.False(vm.SupportsLiveLicenseCheck);
            Assert.False(vm.TestDeviceLicenseCommand.CanExecute(null));
            Assert.Equal(Visibility.Visible, vm.LicenseUnsupportedNoteVisible);
            Assert.Equal("#E5B24C", vm.CrdlStatusBrush);
            Assert.Contains("1.6.0", vm.CrdlBadgeText);

            // Simulate PR #86 fork
            var fullCaps = CrdlCapabilities.ParseHelpOutput(
                "  -check\n  -check-license\n  -check-auth\n  -search string\n  -list string\n  -wvd string\n  -json-progress\n  -output-dir string\n  -file string\n  -url string\n",
                exitCode: 2,
                @"D:\h\crdl.exe");
            applyMethod.Invoke(vm, new object?[] { fullCaps, @"D:\h\crdl.exe", @"C:\tools\ffmpeg.exe" });

            Assert.True(vm.ToolchainReady);
            Assert.True(vm.SupportsLiveLicenseCheck);
            Assert.True(vm.TestDeviceLicenseCommand.CanExecute(null));
            Assert.Equal(Visibility.Collapsed, vm.LicenseUnsupportedNoteVisible);
            Assert.Equal("#52C97E", vm.CrdlStatusBrush);
            Assert.Contains("PR #86", vm.CrdlBadgeText);

            // Simulate missing binary
            applyMethod.Invoke(vm, new object?[] { CrdlCapabilities.Missing(), "", "" });
            Assert.False(vm.ToolchainReady);
            Assert.False(vm.SupportsLiveLicenseCheck);
            Assert.False(vm.TestDeviceLicenseCommand.CanExecute(null));
            Assert.Equal("#F06A6A", vm.CrdlStatusBrush);
        }
        finally
        {
            vm.Shutdown();
            Loc.Instance.CurrentLanguage = prevLang;
        }
    }
}
