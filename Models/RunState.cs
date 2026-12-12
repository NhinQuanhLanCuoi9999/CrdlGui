using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CrdlGui.Models;

/// <summary>Minimal INotifyPropertyChanged base for the view models.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>Verification lifecycle for cookie and Widevine device checks.</summary>
public enum CheckState { Unchecked, Checking, Done }

/// <summary>What a single episode row is doing.</summary>
public enum EpisodeState { Pending, Running, Done, Failed }

/// <summary>One row in the download list.</summary>
public sealed class EpisodeRow : ObservableObject
{
    private EpisodeState _state = EpisodeState.Pending;
    private string? _error;
    private string _detail = "";
    private bool _isSelected;
    private bool _isOnDisk;

    public string Id { get; init; } = "";
    public bool IsDirectUrl { get; init; }
    public required int Season { get; init; }
    public required int Episode { get; init; }
    public required string Title { get; init; }
    public required string Url { get; init; }

    public string Code => IsDirectUrl ? "URL" : $"S{Season:00}E{Episode:00}";

    /// <summary>Row label, e.g. "S01E03  Killing Magic".</summary>
    public string Display => string.IsNullOrEmpty(Title) ? Code : $"{Code}  {Title}";

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public bool IsOnDisk
    {
        get => _isOnDisk;
        set => Set(ref _isOnDisk, value);
    }

    /// <summary>Optional localization key for pending status detail (e.g. skipped reason).</summary>
    public string? DetailKey { get; set; }

    /// <summary>Optional localization key for condensed failure labels so language toggles re-render them.</summary>
    public string? ErrorKey { get; set; }

    public EpisodeState State
    {
        get => _state;
        set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(Glyph));
            OnPropertyChanged(nameof(StateBrush));
            OnPropertyChanged(nameof(DetailDisplay));
        }
    }

    public string? Error
    {
        get => _error;
        set
        {
            if (Set(ref _error, value)) OnPropertyChanged(nameof(DetailDisplay));
        }
    }

    /// <summary>Free-form progress text for the row, e.g. "video 62%".</summary>
    public string Detail
    {
        get => _detail;
        set
        {
            if (Set(ref _detail, value)) OnPropertyChanged(nameof(DetailDisplay));
        }
    }

    /// <summary>
    /// What the row shows on the right. A failed episode keeps its error visible
    /// even if a late progress event would otherwise overwrite the detail.
    /// </summary>
    public string DetailDisplay =>
        _state == EpisodeState.Failed && !string.IsNullOrEmpty(_error) ? _error : _detail;

    public string Glyph => _state switch
    {
        EpisodeState.Pending => "·",
        EpisodeState.Running => "▶",
        EpisodeState.Done => "✓",
        _ => "✗"
    };

    public string StateBrush => _state switch
    {
        EpisodeState.Done => "#52C97E",
        EpisodeState.Failed => "#F06A6A",
        EpisodeState.Running => "#4DB8FF",
        _ => "#858592"
    };
}

/// <summary>A locale offered by the current selection, with its checkbox state.</summary>
public sealed class LocaleOption : ObservableObject
{
    private bool _selected;

    public required string Code { get; init; }
    public string Label { get; init; } = "";

    public bool Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public string Display => string.IsNullOrEmpty(Label) || Label == Code ? Code : $"{Label}  ({Code})";
}
