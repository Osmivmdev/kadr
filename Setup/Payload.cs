using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace KadrSetup
{
    /// <summary>
    /// The Kadr package (a zip) appended to the end of the setup exe:
    /// [installer][zip][zip length on 8 bytes]["KADRPKG1"].
    /// The uninstaller is the installer without the package, so a few hundred KB.
    /// </summary>
    public sealed class Payload
    {
        const string Magic = "KADRPKG1";

        public string ExePath { get; private set; }
        public long Offset { get; private set; }
        public long Length { get; private set; }
        /// <summary>Size of the installer alone, without the package.</summary>
        public long StubLength => Offset;

        long _uncompressed = -1;
        int _fileCount = -1, _longestPath;

        /// <summary>Size of the Kadr files once installed.</summary>
        public long UncompressedSize { get { Measure(); return _uncompressed; } }
        public int FileCount { get { Measure(); return _fileCount; } }
        /// <summary>Length of the longest relative path in the package (Windows 260-character limit).</summary>
        public int LongestPath { get { Measure(); return _longestPath; } }

        /// <summary>Reads the end of the exe; null if it holds no package (the uninstaller case).</summary>
        public static Payload Find(string exePath)
        {
            try
            {
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < 16) return null;
                    fs.Seek(-16, SeekOrigin.End);
                    var tail = new byte[16];
                    int read = 0;
                    while (read < 16)
                    {
                        int n = fs.Read(tail, read, 16 - read);
                        if (n <= 0) return null;
                        read += n;
                    }
                    if (Encoding.ASCII.GetString(tail, 8, 8) != Magic) return null;
                    long length = BitConverter.ToInt64(tail, 0);
                    long offset = fs.Length - 16 - length;
                    if (length <= 0 || offset <= 0) return null;
                    return new Payload { ExePath = exePath, Offset = offset, Length = length };
                }
            }
            catch (Exception ex)
            {
                Log.Write("Lecture du paquet impossible : " + ex.Message);
                return null;
            }
        }

        public ZipArchive OpenZip()
        {
            var fs = new FileStream(ExePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            return new ZipArchive(new SubStream(fs, Offset, Length), ZipArchiveMode.Read, false);
        }

        void Measure()
        {
            if (_fileCount >= 0) return;
            using (var zip = OpenZip())
            {
                var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                _fileCount = files.Count;
                _uncompressed = files.Sum(e => e.Length);
                _longestPath = Math.Max(Engine.UninstallerName.Length, files.Count == 0 ? 0 : files.Max(e => e.FullName.Length));
            }
        }

        /// <summary>Copies the installer without the package (used as the uninstaller).</summary>
        public static void WriteStub(string exePath, string dest)
        {
            var payload = Find(exePath);
            using (var src = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long remaining = payload?.StubLength ?? src.Length;
                var buffer = new byte[1 << 16];
                while (remaining > 0)
                {
                    int n = src.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (n <= 0) break;
                    dst.Write(buffer, 0, n);
                    remaining -= n;
                }
            }
        }
    }

    /// <summary>Read-only window over part of a stream.</summary>
    sealed class SubStream : Stream
    {
        readonly Stream _inner;
        readonly long _start, _length;
        long _position;

        public SubStream(Stream inner, long start, long length)
        {
            _inner = inner;
            _start = start;
            _length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
                _position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _length - _position;
            if (remaining <= 0) return 0;
            if (count > remaining) count = (int)remaining;
            _inner.Position = _start + _position;
            int n = _inner.Read(buffer, offset, count);
            _position += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _position + offset : _length + offset;
            Position = target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Installation log, in %TEMP%\Kadr-Setup.log.</summary>
    static class Log
    {
        public static readonly string FilePath = Path.Combine(Path.GetTempPath(), "Kadr-Setup.log");
        static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Process.GetCurrentProcess().Id}] {message}\r\n", Encoding.UTF8);
            }
            catch { }
        }
    }
}
