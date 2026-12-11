using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;

namespace CrdlGui.Models;

/// <summary>Command that forwards CanExecute to a predicate.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = _ => execute();
        if (canExecute is not null) _canExecute = _ => canExecute();
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => _execute(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>An editable list of locale checkboxes bound from the current episode set.</summary>
public sealed class LocaleList
{
    public ObservableCollection<LocaleOption> Items { get; } = new();

    public IEnumerable<string> SelectedCodes =>
        Items.Where(i => i.Selected).Select(i => i.Code);

    public void Reset(IEnumerable<string> codes, IEnumerable<string>? preferredFirst = null)
    {
        Items.Clear();
        var ordered = new List<string>();

        if (preferredFirst is not null)
        {
            foreach (var pref in preferredFirst)
                if (codes.Contains(pref) && !ordered.Contains(pref))
                    ordered.Add(pref);
        }
        foreach (var code in codes)
            if (!ordered.Contains(code))
                ordered.Add(code);

        foreach (var code in ordered)
            Items.Add(new LocaleOption { Code = code, Label = LanguageNames.Resolve(code) });
    }
}

/// <summary>Human labels for the locale codes the API returns.</summary>
public static class LanguageNames
{
    private static readonly Dictionary<string, string> Map = new()
    {
        ["ja-JP"] = "日本語",
        ["en-US"] = "English",
        ["en-IN"] = "English (India)",
        ["id-ID"] = "Bahasa Indonesia",
        ["ms-MY"] = "Bahasa Melayu",
        ["ca-ES"] = "Català",
        ["de-DE"] = "Deutsch",
        ["es-419"] = "Español (LatAm)",
        ["es-ES"] = "Español (España)",
        ["fr-FR"] = "Français",
        ["it-IT"] = "Italiano",
        ["pl-PL"] = "Polski",
        ["pt-BR"] = "Português (Brasil)",
        ["pt-PT"] = "Português (Portugal)",
        ["vi-VN"] = "Tiếng Việt",
        ["tr-TR"] = "Türkçe",
        ["ru-RU"] = "Русский",
        ["ar-SA"] = "العربية",
        ["hi-IN"] = "हिंदी",
        ["ta-IN"] = "தமிழ்",
        ["te-IN"] = "తెలుగు",
        ["zh-CN"] = "中文 (普通话)",
        ["zh-HK"] = "中文 (粵語)",
        ["zh-TW"] = "中文 (國語)",
        ["ko-KR"] = "한국어",
        ["th-TH"] = "ไทย"
    };

    public static string Resolve(string code) => Map.TryGetValue(code, out var name) ? name : code;
}
