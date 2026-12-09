using System;
using System.Runtime.InteropServices;

namespace Kadr
{
    /// <summary>
    /// Lit une vidéo image par image avec Media Foundation (le décodeur de Windows) : dimensions, durée et
    /// images BGRA de haut en bas. Sert à découper les vidéos et à vérifier celles qu'on produit.
    /// </summary>
    public sealed class VideoReader : IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        public TimeSpan Duration { get; }

        MF.IMFSourceReader _reader;
        readonly int _stride;

        const int FirstVideo = unchecked((int)0xFFFFFFFC);
        const int AllStreams = unchecked((int)0xFFFFFFFE);
        const int MediaSource = unchecked((int)0xFFFFFFFF);
        const int EndOfStream = 0x2;

        public VideoReader(string path)
        {
            MF.Startup();
            MF.Check(MF.MFCreateAttributes(out var attrs, 1));
            MF.Check(attrs.SetUINT32(MF.EnableVideoProcessing, 1)); // conversion en RGB32 par Windows
            MF.Check(MF.MFCreateSourceReaderFromURL(path, attrs, out _reader));
            Marshal.ReleaseComObject(attrs);
            MF.Check(_reader.SetStreamSelection(AllStreams, false));
            MF.Check(_reader.SetStreamSelection(FirstVideo, true));

            MF.Check(MF.MFCreateMediaType(out var wanted));
            MF.Check(wanted.SetGUID(MF.MajorType, MF.MediaTypeVideo));
            MF.Check(wanted.SetGUID(MF.Subtype, MF.FormatRgb32));
            MF.Check(_reader.SetCurrentMediaType(FirstVideo, IntPtr.Zero, wanted));
            Marshal.ReleaseComObject(wanted);

            MF.Check(_reader.GetCurrentMediaType(FirstVideo, out var current));
            MF.Check(current.GetUINT64(MF.FrameSize, out long size));
            Width = (int)(size >> 32);
            Height = (int)(size & 0xFFFFFFFF);
            _stride = current.GetUINT32(MF.DefaultStride, out int stride) >= 0 ? stride : Width * 4;
            Marshal.ReleaseComObject(current);

            var pv = new MF.PropVariant();
            if (_reader.GetPresentationAttribute(MediaSource, MF.PdDuration, ref pv) >= 0)
                Duration = TimeSpan.FromTicks(pv.Value); // unités de 100 ns, comme les ticks
        }

        /// <summary>Image suivante (BGRA, de haut en bas) et son instant ; null à la fin de la vidéo.</summary>
        public byte[] ReadFrame(out TimeSpan time)
        {
            time = TimeSpan.Zero;
            while (true)
            {
                MF.Check(_reader.ReadSample(FirstVideo, 0, out _, out int flags, out long ts, out var sample));
                if ((flags & EndOfStream) != 0) { if (sample != null) Marshal.ReleaseComObject(sample); return null; }
                if (sample == null) continue; // trou dans le flux : on demande la suivante
                time = TimeSpan.FromTicks(ts);
                try
                {
                    MF.Check(sample.ConvertToContiguousBuffer(out var buffer));
                    try
                    {
                        MF.Check(buffer.Lock(out IntPtr data, out _, out _));
                        try
                        {
                            var px = new byte[Width * Height * 4];
                            int abs = Math.Abs(_stride);
                            for (int y = 0; y < Height; y++)
                            {
                                // pas négatif : image rangée de bas en haut
                                int src = _stride >= 0 ? y * abs : (Height - 1 - y) * abs;
                                Marshal.Copy(data + src, px, y * Width * 4, Width * 4);
                            }
                            for (int i = 3; i < px.Length; i += 4) px[i] = 255; // RGB32 : 4e octet indéfini
                            return px;
                        }
                        finally { buffer.Unlock(); }
                    }
                    finally { Marshal.ReleaseComObject(buffer); }
                }
                finally { Marshal.ReleaseComObject(sample); }
            }
        }

        /// <summary>Se place un peu avant l'instant donné (la lecture reprend à l'image clé précédente).</summary>
        public void Seek(TimeSpan at)
        {
            var pv = new MF.PropVariant { Type = 20, Value = Math.Max(0, at.Ticks - TimeSpan.FromMilliseconds(200).Ticks) }; // VT_I8
            var none = Guid.Empty;
            MF.Check(_reader.SetCurrentPosition(ref none, ref pv));
        }

        /// <summary>Image affichée à l'instant donné (la première dont l'instant l'atteint).</summary>
        public byte[] FrameAt(TimeSpan at)
        {
            Seek(at);
            byte[] last = null;
            while (true)
            {
                var f = ReadFrame(out var t);
                if (f == null) return last;
                last = f;
                if (t >= at - TimeSpan.FromMilliseconds(1)) return f;
            }
        }

        public void Dispose()
        {
            if (_reader != null) { Marshal.ReleaseComObject(_reader); _reader = null; }
        }
    }

    /// <summary>
    /// Écrit une vidéo MP4 (H.264) avec Media Foundation : l'encodeur de Windows, matériel quand il existe.
    /// Les images arrivent en BGRA de haut en bas, chacune avec son instant.
    /// </summary>
    public sealed class VideoWriter : IDisposable
    {
        MF.IMFSinkWriter _writer;
        readonly int _stream, _width, _height, _fps;
        long _lastTicks = -1;
        byte[] _lastFrame;

        public VideoWriter(string path, int width, int height, int fps)
        {
            _width = width;
            _height = height;
            _fps = fps;
            MF.Startup();
            MF.Check(MF.MFCreateAttributes(out var attrs, 1));
            MF.Check(attrs.SetUINT32(MF.EnableHardwareTransforms, 1));
            MF.Check(MF.MFCreateSinkWriterFromURL(path, IntPtr.Zero, attrs, out _writer));
            Marshal.ReleaseComObject(attrs);

            long size = (long)width << 32 | (uint)height, rate = (long)fps << 32 | 1, square = 1L << 32 | 1;
            MF.Check(MF.MFCreateMediaType(out var output));
            MF.Check(output.SetGUID(MF.MajorType, MF.MediaTypeVideo));
            MF.Check(output.SetGUID(MF.Subtype, MF.FormatH264));
            MF.Check(output.SetUINT32(MF.AvgBitrate, Bitrate(width, height, fps)));
            MF.Check(output.SetUINT32(MF.InterlaceMode, 2)); // progressif
            MF.Check(output.SetUINT64(MF.FrameSize, size));
            MF.Check(output.SetUINT64(MF.FrameRate, rate));
            MF.Check(output.SetUINT64(MF.PixelAspectRatio, square));
            MF.Check(_writer.AddStream(output, out _stream));
            Marshal.ReleaseComObject(output);

            MF.Check(MF.MFCreateMediaType(out var input));
            MF.Check(input.SetGUID(MF.MajorType, MF.MediaTypeVideo));
            MF.Check(input.SetGUID(MF.Subtype, MF.FormatRgb32));
            MF.Check(input.SetUINT32(MF.InterlaceMode, 2));
            MF.Check(input.SetUINT64(MF.FrameSize, size));
            MF.Check(input.SetUINT64(MF.FrameRate, rate));
            MF.Check(input.SetUINT64(MF.PixelAspectRatio, square));
            MF.Check(input.SetUINT32(MF.DefaultStride, width * 4)); // pas positif : image de haut en bas
            MF.Check(_writer.SetInputMediaType(_stream, input, null));
            Marshal.ReleaseComObject(input);
            MF.Check(_writer.BeginWriting());
        }

        public static int Bitrate(int width, int height, int fps) => (int)Math.Clamp((long)width * height * fps / 6, 1_500_000, 24_000_000);

        /// <summary>Ajoute une image affichée à partir de timeMs (jusqu'à l'image suivante).</summary>
        public void AddFrame(byte[] bgra, long timeMs)
        {
            long ticks = timeMs * 10_000;
            if (_lastFrame != null) WritePending(ticks);
            _lastFrame = bgra;
            _lastTicks = Math.Max(ticks, _lastTicks + 1);
        }

        void WritePending(long untilTicks)
        {
            int len = _width * _height * 4;
            MF.Check(MF.MFCreateMemoryBuffer(len, out var buffer));
            try
            {
                MF.Check(buffer.Lock(out IntPtr data, out _, out _));
                Marshal.Copy(_lastFrame, 0, data, len);
                MF.Check(buffer.Unlock());
                MF.Check(buffer.SetCurrentLength(len));
                MF.Check(MF.MFCreateSample(out var sample));
                try
                {
                    MF.Check(sample.AddBuffer(buffer));
                    MF.Check(sample.SetSampleTime(_lastTicks));
                    MF.Check(sample.SetSampleDuration(Math.Max(1, untilTicks - _lastTicks)));
                    MF.Check(_writer.WriteSample(_stream, sample));
                }
                finally { Marshal.ReleaseComObject(sample); }
            }
            finally { Marshal.ReleaseComObject(buffer); }
        }

        /// <summary>Écrit la dernière image (qui dure jusqu'à endMs) et termine le fichier.</summary>
        public void Finish(long endMs)
        {
            if (_lastFrame != null) WritePending(Math.Max(endMs * 10_000, _lastTicks + 10_000_000L / Math.Max(1, _fps)));
            _lastFrame = null;
            MF.Check(_writer.Finalize_());
        }

        public void Dispose()
        {
            if (_writer != null) { Marshal.ReleaseComObject(_writer); _writer = null; }
        }
    }

    /// <summary>Media Foundation : fonctions, identifiants et interfaces COM utilisés par Kadr.</summary>
    static class MF
    {
        public static readonly Guid EnableVideoProcessing = new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        public static readonly Guid EnableHardwareTransforms = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");
        public static readonly Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid Subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid MediaTypeVideo = new Guid("73646976-0000-0010-8000-00aa00389b71");
        public static readonly Guid FormatRgb32 = new Guid("00000016-0000-0010-8000-00aa00389b71");
        public static readonly Guid FormatH264 = new Guid("34363248-0000-0010-8000-00aa00389b71");
        public static readonly Guid FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid FrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        public static readonly Guid PixelAspectRatio = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        public static readonly Guid InterlaceMode = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid AvgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        public static readonly Guid DefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid PdDuration = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

        static bool _started;
        static readonly object Lock = new object();

        public static void Startup()
        {
            lock (Lock)
            {
                if (_started) return;
                Check(MFStartup(0x20070, 0));
                _started = true;
            }
        }

        public static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        public struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public long Value;
        }

        [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] public static extern int MFCreateAttributes(out IMFAttributes attributes, int initialSize);
        [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfplat.dll")] public static extern int MFCreateMemoryBuffer(int maxLength, out IMFMediaBuffer buffer);
        [DllImport("mfplat.dll")] public static extern int MFCreateSample(out IMFSample sample);
        [DllImport("mfreadwrite.dll")] public static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IMFAttributes attributes, out IMFSourceReader reader);
        [DllImport("mfreadwrite.dll")] public static extern int MFCreateSinkWriterFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr byteStream, IMFAttributes attributes, out IMFSinkWriter writer);

        // Les interfaces COM déclarées en C# ne s'héritent pas : chaque table reprend toutes les méthodes, dans
        // l'ordre de Windows. Les méthodes jamais appelées gardent leur place sans signature utile.
        [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFAttributes
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare();
            [PreserveSig] int GetUINT32(in Guid key, out int value);
            [PreserveSig] int GetUINT64(in Guid key, out long value);
            void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
            void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem();
            void DeleteItem(); void DeleteAllItems();
            [PreserveSig] int SetUINT32(in Guid key, int value);
            [PreserveSig] int SetUINT64(in Guid key, long value);
            void SetDouble();
            [PreserveSig] int SetGUID(in Guid key, in Guid value);
            void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore();
            void GetCount(); void GetItemByIndex(); void CopyAllItems();
        }

        [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFMediaType
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare();
            [PreserveSig] int GetUINT32(in Guid key, out int value);
            [PreserveSig] int GetUINT64(in Guid key, out long value);
            void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
            void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem();
            void DeleteItem(); void DeleteAllItems();
            [PreserveSig] int SetUINT32(in Guid key, int value);
            [PreserveSig] int SetUINT64(in Guid key, long value);
            void SetDouble();
            [PreserveSig] int SetGUID(in Guid key, in Guid value);
            void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore();
            void GetCount(); void GetItemByIndex(); void CopyAllItems();
            void GetMajorType(); void IsCompressedFormat(); void IsEqual(); void GetRepresentation(); void FreeRepresentation();
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSample
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64();
            void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
            void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem();
            void DeleteItem(); void DeleteAllItems(); void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID();
            void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore();
            void GetCount(); void GetItemByIndex(); void CopyAllItems();
            void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
            [PreserveSig] int SetSampleTime(long time);
            void GetSampleDuration();
            [PreserveSig] int SetSampleDuration(long duration);
            void GetBufferCount(); void GetBufferByIndex();
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
            [PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
            void RemoveBufferByIndex(); void RemoveAllBuffers(); void GetTotalLength(); void CopyToBuffer();
        }

        [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
            [PreserveSig] int Unlock();
            void GetCurrentLength();
            [PreserveSig] int SetCurrentLength(int length);
            void GetMaxLength();
        }

        [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSourceReader
        {
            void GetStreamSelection();
            [PreserveSig] int SetStreamSelection(int streamIndex, [MarshalAs(UnmanagedType.Bool)] bool selected);
            void GetNativeMediaType();
            [PreserveSig] int GetCurrentMediaType(int streamIndex, out IMFMediaType type);
            [PreserveSig] int SetCurrentMediaType(int streamIndex, IntPtr reserved, IMFMediaType type);
            [PreserveSig] int SetCurrentPosition(ref Guid timeFormat, ref PropVariant position);
            [PreserveSig] int ReadSample(int streamIndex, int controlFlags, out int actualStream, out int streamFlags, out long timestamp, out IMFSample sample);
            void Flush(); void GetServiceForStream();
            [PreserveSig] int GetPresentationAttribute(int streamIndex, in Guid attribute, ref PropVariant value);
        }

        [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSinkWriter
        {
            [PreserveSig] int AddStream(IMFMediaType targetType, out int streamIndex);
            [PreserveSig] int SetInputMediaType(int streamIndex, IMFMediaType inputType, IMFAttributes encodingParameters);
            [PreserveSig] int BeginWriting();
            [PreserveSig] int WriteSample(int streamIndex, IMFSample sample);
            void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
            [PreserveSig] int Finalize_();
            void GetServiceForStream(); void GetStatistics();
        }
    }
}
