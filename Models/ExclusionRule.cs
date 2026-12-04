using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Borderus.Models;

public sealed class ExclusionRule : INotifyPropertyChanged
{
    private bool _selected;
    private string _group = string.Empty;

    public string Pattern { get; set; } = string.Empty;

    public string Group
    {
        get => _group;
        set
        {
            if (_group == value) return;
            _group = value;
            OnPropertyChanged();
        }
    }

    public DateTime Added { get; set; } = DateTime.Now;

    [JsonIgnore]
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    public string AddedText => Added.ToString("dd.MM.yyyy HH:mm");

    public ExclusionRule Copy() => new()
    {
        Pattern = Pattern,
        Group = Group,
        Added = Added
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
