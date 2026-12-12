using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace CrdlGui.Models;

/// <summary>One series returned by Crunchyroll search or <c>crdl.exe --search</c>.</summary>
public sealed class SearchHit
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("slug")] public string Slug { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("poster")] public string? Poster { get; set; }

    public string Display => string.IsNullOrEmpty(Poster) ? Title : Title;
}

/// <summary>One season returned by Crunchyroll season listing or <c>crdl.exe --list series/&lt;id&gt;</c>.</summary>
public sealed class SeasonEntry : INotifyPropertyChanged
{
    private int _selectedCount;
    private int _episodeCount;

    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("season_number")] public int SeasonNumber { get; set; }
    [JsonPropertyName("series_id")] public string SeriesId { get; set; } = "";

    [JsonIgnore]
    public int SelectedCount
    {
        get => _selectedCount;
        set
        {
            if (_selectedCount == value) return;
            _selectedCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Display));
            OnPropertyChanged(nameof(ComboDisplay));
        }
    }

    [JsonIgnore]
    public int EpisodeCount
    {
        get => _episodeCount;
        set
        {
            if (_episodeCount == value) return;
            _episodeCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ComboDisplay));
        }
    }

    public string Display => $"Season {SeasonNumber}";

    public string ComboDisplay =>
        _selectedCount > 0
            ? (_episodeCount > 0 ? $"Season {SeasonNumber}  [{_selectedCount}/{_episodeCount}]" : $"Season {SeasonNumber}  [{_selectedCount}]")
            : Display;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One episode returned by Crunchyroll episode listing or <c>crdl.exe --list season/&lt;id&gt;</c>. AudioGuid maps
/// a dub locale to the playback GUID that carries it; Subs lists the translation
/// locales the episode actually offers.
/// </summary>
public sealed class EpisodeEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("season")] public int Season { get; set; }
    [JsonPropertyName("episode")] public int Episode { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("slug")] public string Slug { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("series_id")] public string SeriesId { get; set; } = "";
    [JsonPropertyName("audio")] public List<string> Audio { get; set; } = new();
    [JsonPropertyName("audio_guid")] public Dictionary<string, string> AudioGuid { get; set; } = new();
    [JsonPropertyName("subs")] public List<string> Subs { get; set; } = new();

    public string Code => $"S{Season:00}E{Episode:00}";
    public string Display => $"{Code}  {Title}";
}

/// <summary>Verdict emitted by the <c>check</c> event of any verify command.</summary>
public sealed class CheckEvent
{
    public string Check { get; set; } = "";
    public bool Ok { get; set; }
    public string? Detail { get; set; }
    public string? Error { get; set; }
    public Dictionary<string, string> Fields { get; set; } = new();

    public string? Get(string key) => Fields.TryGetValue(key, out var v) ? v : null;
}
