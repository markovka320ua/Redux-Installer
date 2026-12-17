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

        /// <summary>What the archive contains: "redux", "gunpack", "sounds" (filled in by tools/catalog-contents.mjs).</summary>
        [JsonPropertyName("contents")]
        public List<string>? Contents { get; set; }

        [JsonIgnore]
        public bool HasContents => Contents is { Count: > 0 };

        public bool HasTag(string tag) => Contents?.Contains(tag, StringComparer.OrdinalIgnoreCase) == true;

        private string _contentsLabel = "";

        /// <summary>The contents in the user's language, e.g. "Redux · Gun pack · Sounds" (set by the view).</summary>
        [JsonIgnore]
        public string ContentsLabel
        {
            get => _contentsLabel;
            set
            {
                if (_contentsLabel == value) return;
                _contentsLabel = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ContentsLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasContentsLabel)));
            }
        }

        [JsonIgnore]
        public bool HasContentsLabel => _contentsLabel.Length > 0;

        private string _kindLabel = "";

        /// <summary>"Gun pack" / "Sounds" for entries that are not a full Redux (set by the view); empty otherwise.</summary>
        [JsonIgnore]
        public string KindLabel
        {
            get => _kindLabel;
            set
            {
                if (_kindLabel == value) return;
                _kindLabel = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KindLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasKindLabel)));
            }
        }

        [JsonIgnore]
        public bool HasKindLabel => _kindLabel.Length > 0;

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

        private bool _isNew;

        /// <summary>True when this entry appeared in the catalog after the user last looked at it.</summary>
        [JsonIgnore]
        public bool IsNew
        {
            get => _isNew;
            set
            {
                if (_isNew == value) return;
                _isNew = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNew)));
            }
        }

        private bool _isDownloaded;

        /// <summary>True when the archive is already in the library (installing needs no download).</summary>
        [JsonIgnore]
        public bool IsDownloaded
        {
            get => _isDownloaded;
            set
            {
                if (_isDownloaded == value) return;
                _isDownloaded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDownloaded)));
            }
        }

        /// <summary>Stable identity of the entry: its id, or the title when the catalog has no id.</summary>
        [JsonIgnore]
        public string Key => string.IsNullOrWhiteSpace(Id) ? Title : Id;

        /// <summary>"1.95 GB" → bytes (0 when the size is missing or unreadable). Used for sorting.</summary>
        [JsonIgnore]
        public long SizeBytes
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Size)) return 0;

                var text = Size.Trim().Replace(',', '.');
                var split = 0;
                while (split < text.Length && (char.IsDigit(text[split]) || text[split] == '.')) split++;

                if (!double.TryParse(text[..split], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var number))
                {
                    return 0;
                }

                var unit = text[split..].Trim().ToUpperInvariant();
                double factor = unit switch
                {
                    "KB" or "КБ" => 1024d,
                    "MB" or "МБ" => 1024d * 1024,
                    "GB" or "ГБ" => 1024d * 1024 * 1024,
                    "TB" or "ТБ" => 1024d * 1024 * 1024 * 1024,
                    _ => 1d
                };

                return (long)(number * factor);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
