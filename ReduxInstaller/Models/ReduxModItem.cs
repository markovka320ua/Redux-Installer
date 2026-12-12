using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace ReduxInstaller.Models
{
    /// <summary>One entry of the Redux catalog (redux_mods.json).</summary>
    public class ReduxModItem : INotifyPropertyChanged
    {
        private ImageSource? _thumbnail;

        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;

        [JsonPropertyName("badge")]
        public string? Badge { get; set; }

        [JsonPropertyName("image_url")]
        public string ImageUrl { get; set; } = string.Empty;

        [JsonPropertyName("video_url")]
        public string? VideoUrl { get; set; }

        [JsonPropertyName("download_url")]
        public string DownloadUrl { get; set; } = string.Empty;

        [JsonPropertyName("short_description")]
        public string ShortDescription { get; set; } = string.Empty;

        [JsonPropertyName("full_description")]
        public string FullDescription { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public string? Size { get; set; }

        [JsonPropertyName("author")]
        public string? Author { get; set; }

        [JsonPropertyName("date")]
        public string? Date { get; set; }

        [JsonIgnore]
        public bool HasVideo => !string.IsNullOrWhiteSpace(VideoUrl);

        [JsonIgnore]
        public bool HasBadge => !string.IsNullOrWhiteSpace(Badge);

        [JsonIgnore]
        public bool HasAuthor => !string.IsNullOrWhiteSpace(Author);

        [JsonIgnore]
        public bool HasSize => !string.IsNullOrWhiteSpace(Size);

        [JsonIgnore]
        public bool HasVersion => !string.IsNullOrWhiteSpace(Version);

        [JsonIgnore]
        public bool HasDate => !string.IsNullOrWhiteSpace(Date);

        /// <summary>Cover image, loaded in the background by the catalog service.</summary>
        [JsonIgnore]
        public ImageSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (ReferenceEquals(_thumbnail, value)) return;
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasThumbnail)));
            }
        }

        [JsonIgnore]
        public bool HasThumbnail => _thumbnail != null;

        private bool _isInstalled;

        /// <summary>True when this mod is the one currently installed in the game folder.</summary>
        [JsonIgnore]
        public bool IsInstalled
        {
            get => _isInstalled;
            set
            {
                if (_isInstalled == value) return;
                _isInstalled = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInstalled)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
