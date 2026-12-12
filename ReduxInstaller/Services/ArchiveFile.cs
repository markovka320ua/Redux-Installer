using System.Text;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace ReduxInstaller.Services
{
    public enum ArchiveError
    {
        NotAnArchive,
        PasswordProtected,
        Corrupted,
        Empty
    }

    public sealed class ArchiveException : Exception
    {
        public ArchiveError Error { get; }

        public ArchiveException(ArchiveError error, string message, Exception? inner = null) : base(message, inner)
        {
            Error = error;
        }
    }

    public sealed class ArchiveEntryInfo
    {
        /// <summary>Path inside the archive, always with forward slashes.</summary>
        public string Path { get; }
        public long Size { get; }

        public ArchiveEntryInfo(string path, long size)
        {
            Path = path;
            Size = size;
        }
    }

    /// <summary>Uniform read access to ZIP, RAR and 7z archives.</summary>
    public sealed class ArchiveFile : IDisposable
    {
        private readonly IArchive _archive;
        private readonly bool _sequential;

        public string Format { get; }
        public IReadOnlyList<ArchiveEntryInfo> Entries { get; }

        private ArchiveFile(IArchive archive, List<ArchiveEntryInfo> entries)
        {
            _archive = archive;
            Entries = entries;
            Format = archive.Type switch
            {
                ArchiveType.Zip => "ZIP",
                ArchiveType.Rar => "RAR",
                ArchiveType.SevenZip => "7z",
                ArchiveType.Tar => "TAR",
                ArchiveType.GZip => "GZ",
                _ => archive.Type.ToString()
            };

            // Solid archives can only be unpacked efficiently front to back.
            _sequential = archive.Type == ArchiveType.SevenZip || archive.IsSolid;
        }

        public static ArchiveFile Open(string path)
        {
            if (!File.Exists(path))
            {
                throw new ArchiveException(ArchiveError.NotAnArchive, $"File not found: {path}");
            }

            if (!HasArchiveSignature(path))
            {
                // Typically an HTML page saved by a "download" link that needs a browser.
                throw new ArchiveException(ArchiveError.NotAnArchive, "The file is not a ZIP, RAR or 7z archive");
            }

            IArchive? archive = null;
            try
            {
                archive = ArchiveFactory.OpenArchive(path, CreateOptions());

                var entries = new List<ArchiveEntryInfo>();
                foreach (var entry in archive.Entries)
                {
                    if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;

                    if (entry.IsEncrypted)
                    {
                        throw new ArchiveException(ArchiveError.PasswordProtected, "The archive is password protected");
                    }

                    entries.Add(new ArchiveEntryInfo(Normalize(entry.Key), Math.Max(0, entry.Size)));
                }

                if (entries.Count == 0)
                {
                    throw new ArchiveException(ArchiveError.Empty, "The archive contains no files");
                }

                return new ArchiveFile(archive, entries);
            }
            catch (ArchiveException)
            {
                archive?.Dispose();
                throw;
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException || IsPasswordError(ex))
            {
                archive?.Dispose();
                throw new ArchiveException(ArchiveError.PasswordProtected, "The archive is password protected", ex);
            }
            catch (InvalidOperationException ex)
            {
                archive?.Dispose();
                throw new ArchiveException(ArchiveError.NotAnArchive, "The file is not a supported archive", ex);
            }
            catch (Exception ex)
            {
                archive?.Dispose();
                throw new ArchiveException(ArchiveError.Corrupted, "The archive is damaged or incomplete", ex);
            }
        }

        /// <summary>
        /// Calls <paramref name="handler"/> with an open stream for every wanted entry.
        /// </summary>
        public void ExtractFiles(
            ISet<string> wantedPaths,
            Action<ArchiveEntryInfo, Stream> handler,
            CancellationToken cancellationToken)
        {
            try
            {
                if (_sequential)
                {
                    using var reader = _archive.ExtractAllEntries();
                    while (reader.MoveToNextEntry())
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var entry = reader.Entry;
                        if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;

                        var key = Normalize(entry.Key);
                        if (!wantedPaths.Contains(key)) continue;

                        using var stream = reader.OpenEntryStream();
                        handler(new ArchiveEntryInfo(key, Math.Max(0, entry.Size)), stream);
                    }
                }
                else
                {
                    foreach (var entry in _archive.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;

                        var key = Normalize(entry.Key);
                        if (!wantedPaths.Contains(key)) continue;

                        using var stream = entry.OpenEntryStream();
                        handler(new ArchiveEntryInfo(key, Math.Max(0, entry.Size)), stream);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArchiveException)
            {
                throw;
            }
            catch (IOException)
            {
                // Disk errors (no space, file in use) are not archive problems – let the caller report them as is.
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException || IsPasswordError(ex))
            {
                throw new ArchiveException(ArchiveError.PasswordProtected, "The archive is password protected", ex);
            }
            catch (Exception ex)
            {
                throw new ArchiveException(ArchiveError.Corrupted, "The archive is damaged or incomplete", ex);
            }
        }

        private static ReaderOptions CreateOptions()
        {
            var options = new ReaderOptions { LeaveStreamOpen = false };
            try
            {
                // ZIPs made by the Windows shell store Cyrillic names in the OEM code page.
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                options.ArchiveEncoding = new ArchiveEncoding { Default = Encoding.GetEncoding(866) };
            }
            catch
            {
                // keep library defaults
            }

            return options;
        }

        private static bool IsPasswordError(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                var name = e.GetType().Name;
                if (name.Contains("Crypt", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
                    e.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                    e.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string Normalize(string key)
        {
            var path = key.Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
            return path.TrimStart('/');
        }

        /// <summary>Checks the magic bytes: ZIP ("PK"), RAR ("Rar!"), 7z, GZip, TAR.</summary>
        public static bool HasArchiveSignature(string path)
        {
            try
            {
                var header = new byte[512];
                int read;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    read = stream.Read(header, 0, header.Length);
                }

                bool StartsWith(params byte[] signature)
                    => read >= signature.Length && header.AsSpan(0, signature.Length).SequenceEqual(signature);

                return StartsWith(0x50, 0x4B, 0x03, 0x04) ||            // ZIP
                       StartsWith(0x50, 0x4B, 0x05, 0x06) ||            // empty ZIP
                       StartsWith(0x50, 0x4B, 0x07, 0x08) ||            // spanned ZIP
                       StartsWith(0x52, 0x61, 0x72, 0x21, 0x1A, 0x07) || // RAR 4 / 5
                       StartsWith(0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C) || // 7z
                       StartsWith(0x1F, 0x8B) ||                        // GZip
                       (read >= 262 && header.AsSpan(257, 5).SequenceEqual("ustar"u8)); // TAR
            }
            catch
            {
                return false;
            }
        }

        public void Dispose() => _archive.Dispose();
    }
}
