using System;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.IO;

namespace Flashback
{
    // Media Foundation 编码器。所有 COM 调用及回调均在采集线程上执行。
    // 直接使用系统 MFT，可在不安装额外运行库的 Windows 上工作。
    sealed class VideoEncoder : IDisposable
    {
        readonly int width, height, rate, bitrate, gop, imageBytes;
        readonly string codec;
        Guid EncodedSubtype { get { return CodecId(codec); } }
        readonly long frameTime, period;
        readonly Action<long, long, bool, byte[]> emit;
        IntPtr transform, activate, events, properties;
        int credits, outputCapacity;
        bool provides, draining, drained, streaming;
        long firstTime = -1, nextKey, lastOutput = -1;
        public byte[] SequenceHeader { get; private set; }
        public string Backend { get; private set; }

        static Guid CodecId(string codec)
        {
            if (codec == "H264") return Avc;
            if (codec == "HEVC") return Hevc;
            if (codec == "AV1") return Av1;
            throw new ArgumentException("未知视频格式 " + codec);
        }

        // 仅查询系统注册的硬件编码器名称。用户指定设备后，不自动改用另一块显卡。
        public static string[] HardwareNames(string codec)
        {
            IntPtr list = IntPtr.Zero;
            int count = 0;
            var names = new List<string>();
            try
            {
                var info = new TypeInfo { Major = Video, Minor = CodecId(codec) };
                if (MFTEnumEx(Encoders, 4, IntPtr.Zero, ref info, out list, out count) >= 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        string name = GetName(Marshal.ReadIntPtr(list, i * IntPtr.Size));
                        if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name)) names.Add(name);
                    }
                }
            }
            finally { ReleaseList(list, count); }
            return names.ToArray();
        }

        static void ReleaseList(IntPtr list, int count)
        {
            if (list == IntPtr.Zero) return;
            for (int i = 0; i < count; i++) Marshal.Release(Marshal.ReadIntPtr(list, i * IntPtr.Size));
            Marshal.FreeCoTaskMem(list);
        }

        public VideoEncoder(int width, int height, int fps, int mbps, int keySeconds, string codec,
                            string acceleration, Action<long, long, bool, byte[]> emit)
        {
            if (width <= 0 || height <= 0 || ((width | height) & 1) != 0 ||
                fps < 1 || mbps < 1 || keySeconds < 1 || emit == null)
                throw new ArgumentException("视频尺寸、帧率或码率无效。");
            this.width = width; this.height = height; rate = fps; this.codec = codec;
            this.emit = emit; bitrate = checked(mbps * 1000000);
            imageBytes = checked(width * height * 3 / 2);
            gop = checked(rate * keySeconds);
            frameTime = 10000000L / fps; period = 10000000L * keySeconds;
            SequenceHeader = new byte[0];
            string reason = "";
            if (acceleration != null && acceleration.StartsWith("GPU:", StringComparison.Ordinal))
            {
                string selected = acceleration.Substring(4);
                if (TryFind(true, selected, ref reason)) return;
                throw new InvalidOperationException("无法使用指定编码器 " + selected + "。请重新选择设备或改为自动。" +
                    (reason.Length > 0 ? "\n" + reason : ""));
            }
            if (acceleration != "Software" && TryFind(true, null, ref reason)) return;
            if (acceleration != "Hardware" && TryFind(false, null, ref reason)) return;
            throw new InvalidOperationException("无法启用 " + codec + " 编码器。请尝试 H.264、软件编码或降低分辨率。" +
                (reason.Length > 0 ? "\n" + reason : ""));
        }

        bool TryFind(bool hw, string selected, ref string reason)
        {
            var info = new TypeInfo { Major = Video, Minor = EncodedSubtype };
            IntPtr list = IntPtr.Zero;
            int count = 0;
            try
            {
                // 分开枚举硬件和软件，防止同一编码器重复初始化。
                int result = MFTEnumEx(Encoders, hw ? 4 : 3, IntPtr.Zero, ref info, out list, out count);
                if (result < 0 || count == 0) return false;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    string name = GetName(item);
                    if (selected != null && !string.Equals(selected, name, StringComparison.Ordinal)) continue;
                    try
                    {
                        Guid iid = new Guid("bf94c121-5b05-4e6f-8000-ba598961414d");
                        Check(Method<Activate>(item, 33)(item, ref iid, out transform), "加载编码器");
                        Marshal.AddRef(item);
                        activate = item;
                        Configure();
                        Backend = (hw ? "GPU · " : "CPU · ") + name;
                        return true;
                    }
                    catch (Exception e)
                    {
                        reason = name + " · " + e.Message;
                        Dispose();
                    }
                }
                return false;
            }
            finally { ReleaseList(list, count); }
        }

        static string GetName(IntPtr item)
        {
            IntPtr raw;
            int n;
            Guid key = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");
            if (Method<GetAllocated>(item, 13)(item, ref key, out raw, out n) < 0) return "Media Foundation";
            try { return Marshal.PtrToStringUni(raw, n); }
            finally { Marshal.FreeCoTaskMem(raw); }
        }


        // 一些 AMD 编码器要求显式绑定硬件设备，避免在双显卡电脑上打开另一块显卡。
        IntPtr manager;
        [StructLayout(LayoutKind.Explicit, Size=320)]
        struct AdapterInfo { [FieldOffset(256)] public uint Vendor; }
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
        [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr module, int flags,
            IntPtr levels, int count, int version, out IntPtr device, out int featureLevel, out IntPtr context);
        [DllImport("mfplat.dll")] static extern int MFCreateDXGIDeviceManager(out int token, out IntPtr manager);
        delegate int GetDesc(IntPtr self, out AdapterInfo info);
        delegate int ResetDevice(IntPtr self, IntPtr device, int token);
        void BindAmd()
        {
            Guid factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            Guid multiId = new Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0");
            IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, device = IntPtr.Zero;
            IntPtr context = IntPtr.Zero, mt = IntPtr.Zero;
            try
            {
                Check(CreateDXGIFactory1(ref factoryId, out factory), "DXGI");
                for (int i = 0; Method<GetIndexed>(factory, 12)(factory, i, out adapter) >= 0; i++)
                {
                    AdapterInfo info;
                    if (Method<GetDesc>(adapter, 10)(adapter, out info) >= 0 && info.Vendor == 0x1002)
                    {
                        int level, token;
                        Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x820, IntPtr.Zero, 0, 7,
                            out device, out level, out context), "AMD D3D11");
                        Check(Marshal.QueryInterface(device, ref multiId, out mt), "D3D11 多线程保护");
                        Method<SetLength>(mt, 5)(mt, 1);
                        Check(MFCreateDXGIDeviceManager(out token, out manager), "创建图形设备管理器");
                        Check(Method<ResetDevice>(manager, 7)(manager, device, token), "设置编码设备");
                        Check(Method<SendMessage>(transform, 23)(transform, 2, manager), "绑定 AMD 编码设备");
                        return;
                    }
                    Free(ref adapter);
                }
            }
            finally
            {
                Free(ref mt); Free(ref context); Free(ref device); Free(ref adapter); Free(ref factory);
            }
        }


        void Configure()
        {
            IntPtr attr = IntPtr.Zero, source = IntPtr.Zero, target = IntPtr.Zero;
            try
            {
                if (Method<GetPtr>(transform, 8)(transform, out attr) >= 0 && attr != IntPtr.Zero)
                {
                    if (GetNumber(attr, Async) != 0)
                    {
                        Check(SetNumber(attr, AsyncUnlock, 1), "解锁异步编码器");
                        Guid iid = new Guid("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d");
                        Check(Marshal.QueryInterface(transform, ref iid, out events), "读取编码器事件");
                    }
                    SetNumber(attr, LowLatency, 1);
                }
                if (GetName(activate).StartsWith("AMD", StringComparison.OrdinalIgnoreCase)) BindAmd();
                Guid api = new Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
                Marshal.QueryInterface(transform, ref api, out properties);
                Settings();

                // 编码器需要先协商压缩后的输出格式，再协商 NV12 输入。
                target = MakeType(EncodedSubtype);
                Check(SetNumber(target, BitRate, bitrate), "设置码率");
                if (codec != "AV1") SetNumber(target, Profile, codec == "H264" ? 100 : 1);
                SetType setOutput = Method<SetType>(transform, 16);
                int hr = setOutput(transform, 0, target, 0);
                if (hr < 0 && codec == "H264")
                {
                    SetNumber(target, Profile, 77);
                    hr = setOutput(transform, 0, target, 0);
                }
                if (hr < 0)
                {
                    Guid profile = Profile;
                    Method<DeleteItem>(target, 19)(target, ref profile);
                    hr = setOutput(transform, 0, target, 0);
                }
                Check(hr, "视频输出格式");
                source = MakeType(Nv12);
                Check(Method<SetType>(transform, 15)(transform, 0, source, 0), "NV12 输入格式");
                Settings();
                GetOutputInfo();
                Message(0x10000000); // BEGIN_STREAMING
                streaming = true;
                Message(0x10000003); // START_OF_STREAM
                ReadHeader();
                if (events != IntPtr.Zero) WaitForEvent(false);
            }
            finally { Free(ref attr); Free(ref source); Free(ref target); }
        }

        void Settings()
        {
            // ICodecAPI 为可选能力。个别驱动不接受全部选项，媒体类型仍指定目标码率。
            SetOption(RateControl, 0, false);
            SetOption(MeanBitRate, bitrate, false);
            SetOption(GopSize, gop, false);
            SetOption(BPictures, 0, false);
            SetOption(LowLatency, -1, true);
            if (events == IntPtr.Zero) SetOption(QualityVsSpeed, 20, false);
        }

        void SetOption(Guid key, int value, bool flag)
        {
            if (properties == IntPtr.Zero) return;
            Variant v = new Variant { Type = (ushort)(flag ? 11 : 19), Value = value };
            Method<SetValue>(properties, 9)(properties, ref key, ref v);
        }

        IntPtr MakeType(Guid subtype)
        {
            IntPtr type;
            Check(MFCreateMediaType(out type), "创建视频格式");
            try
            {
                PutGuid(type, MajorType, Video); PutGuid(type, Subtype, subtype);
                PutPair(type, FrameSize, width, height);
                PutPair(type, FrameRate, rate, 1); PutPair(type, Aspect, 1, 1);
                Check(SetNumber(type, Interlace, 2), "逐行扫描");
                return type;
            }
            catch { Free(ref type); throw; }
        }

        void GetOutputInfo()
        {
            StreamInfo info;
            Check(Method<GetInfo>(transform, 7)(transform, 0, out info), "视频输出流");
            provides = (info.Flags & 0x300) != 0;
            outputCapacity = info.Size > 0 ? info.Size : Math.Max(2 * 1024 * 1024, imageBytes);
        }

        void ReadHeader()
        {
            IntPtr type = IntPtr.Zero, raw = IntPtr.Zero;
            try
            {
                if (Method<GetIndexed>(transform, 18)(transform, 0, out type) < 0) return;
                Guid key = new Guid("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
                int length;
                if (Method<GetAllocated>(type, 16)(type, ref key, out raw, out length) < 0 || length < 1) return;
                byte[] data = new byte[length];
                Marshal.Copy(raw, data, 0, length);
                SequenceHeader = data;
            }
            finally
            {
                if (raw != IntPtr.Zero) Marshal.FreeCoTaskMem(raw);
                Free(ref type);
            }
        }

        public void Push(byte[] nv12, long time100ns)
        {
            if (nv12 == null || nv12.Length < imageBytes) throw new ArgumentException("NV12 帧长度不足。");
            if (transform == IntPtr.Zero || draining) throw new InvalidOperationException("编码器已停止。");
            if (events != IntPtr.Zero) WaitForEvent(false);
            if (firstTime < 0) { firstTime = time100ns; nextKey = time100ns + period; }
            // 掉帧时也按真实时间触发关键帧，避免缓存向过去延伸。
            if (time100ns + frameTime / 2 >= nextKey)
            {
                SetOption(ForceKey, 1, false);
                nextKey += period * ((time100ns + frameTime / 2 - nextKey) / period + 1);
            }
            IntPtr sample = Allocate(imageBytes, nv12);
            try
            {
                Check(Method<SetTime>(sample, 36)(sample, time100ns), "帧时间戳");
                Check(Method<SetTime>(sample, 38)(sample, frameTime), "帧时长");
                Check(Method<SetType>(transform, 24)(transform, 0, sample, 0), "提交视频帧");
                if (events != IntPtr.Zero) credits--;
            }
            finally { Free(ref sample); }

            if (events != IntPtr.Zero) ReadEvents();
            else while (Output()) { }
        }

        public void Drain()
        {
            if (draining || transform == IntPtr.Zero) return;
            draining = true;
            Message(0x10000002); // END_OF_STREAM
            Message(1); // COMMAND_DRAIN
            if (events != IntPtr.Zero) WaitForEvent(true);
            else while (Output()) { }
            drained = true;
        }

        void WaitForEvent(bool finish)
        {
            Stopwatch waited = Stopwatch.StartNew();
            for (;;)
            {
                ReadEvents();
                if (finish ? drained : credits > 0) return;
                if (waited.ElapsedMilliseconds > 2500)
                    throw new TimeoutException("视频编码器未响应，请尝试软件编码。");
                Thread.Sleep(1);
            }
        }

        void ReadEvents()
        {
            for (;;)
            {
                IntPtr ev;
                int hr = Method<GetIndexed>(events, 3)(events, 1, out ev); // NO_WAIT
                if (hr == -1072873856) return; // MF_E_NO_EVENTS_AVAILABLE
                Check(hr, "读取视频事件");
                try
                {
                    int kind, status;
                    Check(Method<GetInt>(ev, 33)(ev, out kind), "视频事件类型");
                    Check(Method<GetInt>(ev, 35)(ev, out status), "视频事件状态");
                    Check(status, "硬件编码");
                    if (kind == 601) credits++;
                    else if (kind == 602) Output();
                    else if (kind == 603) { drained = true; return; }
                }
                finally { Free(ref ev); }
            }
        }

        // 每个异步 HaveOutput 事件只取一个样本。同步编码器则持续读到 NEED_MORE_INPUT。
        bool Output()
        {
            IntPtr own = provides ? IntPtr.Zero : Allocate(outputCapacity, null);
            OutputBuffer result = new OutputBuffer { Sample = own };
            try
            {
                int flags;
                int hr = Method<ProcessOutput>(transform, 25)(transform, 0, 1, ref result, out flags);
                if (hr == -1072861838) return false;
                if (hr == -1072861855)
                {
                    IntPtr type = IntPtr.Zero;
                    try
                    {
                        Check(Method<GetTypeAt>(transform, 14)(transform, 0, 0, out type), "读取新视频格式");
                        Check(Method<SetType>(transform, 16)(transform, 0, type, 0), "切换视频格式");
                        GetOutputInfo(); ReadHeader();
                    }
                    finally { Free(ref type); }
                    return true;
                }
                Check(hr, "编码视频帧");
                if (result.Sample == IntPtr.Zero || (result.Status & 0x300) == 0x300) return false;
                EmitSample(result.Sample);
                return true;
            }
            finally
            {
                Free(ref result.Events);
                if (result.Sample != own) Free(ref result.Sample);
                Free(ref own);
            }
        }

        void EmitSample(IntPtr sample)
        {
            IntPtr buffer = IntPtr.Zero;
            byte[] data;
            try
            {
                Check(Method<GetPtr>(sample, 41)(sample, out buffer), "合并编码数据");
                IntPtr raw; int length, capacity;
                Check(Method<LockBuffer>(buffer, 3)(buffer, out raw, out capacity, out length), "读取编码数据");
                try
                {
                    if (length == 0) return;
                    data = new byte[length];
                    Marshal.Copy(raw, data, 0, length);
                }
                finally { Method<Simple>(buffer, 4)(buffer); }
            }
            finally { Free(ref buffer); }

            long time, duration;
            if (Method<GetTime>(sample, 35)(sample, out time) < 0) time = lastOutput < 0 ? firstTime : lastOutput + frameTime;
            if (Method<GetTime>(sample, 37)(sample, out duration) < 0 || duration <= 0) duration = frameTime;
            bool key = GetNumber(sample, CleanPoint) != 0;
            if (codec == "AV1")
            {
                // AV1 使用 OBU 而非 Annex B 的 NAL，保留驱动提供的原始字节。
                if (SequenceHeader.Length == 0 && (key || lastOutput < 0)) ReadHeader();
                lastOutput = time;
                emit(time, duration, key, data);
                return;
            }
            // 识别 Annex B 中的 IDR 和参数集。部分 MFT 不设置 CleanPoint 或序列头属性。
            bool parameter = false;
            int pos = StartCode(data, 0);
            if (SequenceHeader.Length == 0) ReadHeader();
            MemoryStream headers = null;
            while (pos >= 0)
            {
                int payload = data[pos + 2] == 1 ? pos + 3 : pos + 4;
                if (payload >= data.Length) break;
                int unit = codec == "H264" ? data[payload] & 31 : (data[payload] >> 1) & 63;
                bool isFrame = codec == "H264" ? unit >= 1 && unit <= 5 : unit <= 31;
                if (isFrame)
                {
                    if (codec == "H264" ? unit == 5 : unit >= 16 && unit <= 21) key = true;
                    break;
                }
                int next = StartCode(data, payload + 1);
                if (codec == "H264" ? unit == 7 || unit == 8 : unit >= 32 && unit <= 34)
                {
                    parameter = true;
                    if (headers == null) headers = new MemoryStream();
                    headers.Write(data, pos, (next < 0 ? data.Length : next) - pos);
                }
                pos = next;
            }
            if (headers != null) SequenceHeader = headers.ToArray();
            if (key && !parameter && StartCode(SequenceHeader, 0) == 0)
            {
                byte[] joined = new byte[SequenceHeader.Length + data.Length];
                Buffer.BlockCopy(SequenceHeader, 0, joined, 0, SequenceHeader.Length);
                Buffer.BlockCopy(data, 0, joined, SequenceHeader.Length, data.Length);
                data = joined;
            }
            lastOutput = time;
            emit(time, duration, key, data);
        }

        static int StartCode(byte[] data, int from)
        {
            for (int n = from; n + 3 < data.Length; n++)
            {
                if (data[n] == 0 && data[n + 1] == 0 && (data[n + 2] == 1 ||
                    (data[n + 2] == 0 && data[n + 3] == 1))) return n;
            }
            return -1;
        }

        static IntPtr Allocate(int size, byte[] input)
        {
            IntPtr sample = IntPtr.Zero, mem = IntPtr.Zero;
            try
            {
                Check(MFCreateSample(out sample), "创建视频帧");
                Check(MFCreateMemoryBuffer(size, out mem), "分配视频缓冲区");
                if (input != null)
                {
                    IntPtr raw; int capacity, length;
                    Check(Method<LockBuffer>(mem, 3)(mem, out raw, out capacity, out length), "写入视频帧");
                    try { Marshal.Copy(input, 0, raw, size); }
                    finally { Method<Simple>(mem, 4)(mem); }
                    Check(Method<SetLength>(mem, 6)(mem, size), "设置视频帧长度");
                }
                Check(Method<AddBuffer>(sample, 42)(sample, mem), "绑定视频缓冲区");
                return sample;
            }
            catch { Free(ref sample); throw; }
            finally { Free(ref mem); }
        }

        void Message(int id)
        {
            Check(Method<SendMessage>(transform, 23)(transform, id, IntPtr.Zero), "编码器状态切换");
        }

        public void Dispose()
        {
            if (streaming && transform != IntPtr.Zero)
            {
                SendMessage send = Method<SendMessage>(transform, 23);
                send(transform, 0, IntPtr.Zero);
                send(transform, 0x10000001, IntPtr.Zero);
            }
            streaming = false;
            Free(ref properties); Free(ref events);
            if (activate != IntPtr.Zero) Method<Simple>(activate, 34)(activate);
            Free(ref transform); Free(ref activate); Free(ref manager);
            credits = 0;
        }

        // 以下声明对应 mfapi.h、mftransform.h、codecapi.h 中使用的 COM 方法。
        static T Method<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }
        static void Check(int hr, string step)
        {
            if (hr < 0) throw new COMException(step + " (0x" + hr.ToString("X8") + ")", hr);
        }
        static void Free(ref IntPtr p)
        {
            if (p != IntPtr.Zero) Marshal.Release(p);
            p = IntPtr.Zero;
        }
        static int GetNumber(IntPtr p, Guid key)
        {
            int value;
            return Method<Get32>(p, 7)(p, ref key, out value) >= 0 ? value : 0;
        }
        static int SetNumber(IntPtr p, Guid key, int value)
        {
            return Method<Put32>(p, 21)(p, ref key, value);
        }
        static void PutGuid(IntPtr p, Guid key, Guid value)
        {
            Check(Method<SetGuid>(p, 24)(p, ref key, ref value), "视频格式标识");
        }
        static void PutPair(IntPtr p, Guid key, int x, int y)
        {
            Check(Method<Put64>(p, 22)(p, ref key, ((long)x << 32) | (uint)y), "设置视频参数");
        }

        [StructLayout(LayoutKind.Sequential)] struct TypeInfo { public Guid Major, Minor; }
        [StructLayout(LayoutKind.Sequential)] struct StreamInfo { public int Flags, Size, Alignment; }
        [StructLayout(LayoutKind.Sequential)] struct OutputBuffer
        {
            public int StreamId;
            public IntPtr Sample;
            public int Status;
            public IntPtr Events;
        }
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct Variant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public int Value;
        }
        [DllImport("mfplat.dll")] static extern int MFTEnumEx(Guid category, int flags, IntPtr input,
            ref TypeInfo output, out IntPtr objects, out int count);
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out IntPtr buffer);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
        delegate int Activate(IntPtr p, ref Guid iid, out IntPtr value);
        delegate int Simple(IntPtr p);
        delegate int GetPtr(IntPtr p, out IntPtr value);
        delegate int GetInt(IntPtr p, out int value);
        delegate int GetAllocated(IntPtr p, ref Guid key, out IntPtr raw, out int length);
        delegate int Get32(IntPtr p, ref Guid key, out int value);
        delegate int Put32(IntPtr p, ref Guid key, int value);
        delegate int Put64(IntPtr p, ref Guid key, long value);
        delegate int SetGuid(IntPtr p, ref Guid key, ref Guid value);
        delegate int DeleteItem(IntPtr p, ref Guid key);
        delegate int SetValue(IntPtr p, ref Guid key, ref Variant value);
        delegate int GetIndexed(IntPtr p, int n, out IntPtr value);
        delegate int GetInfo(IntPtr p, int n, out StreamInfo value);
        delegate int GetTypeAt(IntPtr p, int stream, int n, out IntPtr value);
        delegate int SetType(IntPtr p, int stream, IntPtr type, int flags);
        delegate int ProcessOutput(IntPtr p, int flags, int count, ref OutputBuffer result, out int status);
        delegate int SendMessage(IntPtr p, int id, IntPtr value);
        delegate int GetTime(IntPtr p, out long value);
        delegate int SetTime(IntPtr p, long value);
        delegate int AddBuffer(IntPtr p, IntPtr buffer);
        delegate int LockBuffer(IntPtr p, out IntPtr data, out int capacity, out int length);
        delegate int SetLength(IntPtr p, int length);

        static readonly Guid Encoders = new Guid("f79eac7d-e545-4387-bdee-d647d7bde42a"),
            Video = new Guid("73646976-0000-0010-8000-00aa00389b71"),
            Avc = new Guid("34363248-0000-0010-8000-00aa00389b71"),
            Av1 = new Guid("31305641-0000-0010-8000-00aa00389b71"),
            Hevc = new Guid("43564548-0000-0010-8000-00aa00389b71"),
            Nv12 = new Guid("3231564e-0000-0010-8000-00aa00389b71"),
            MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),
            Subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d"),
            FrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
            Aspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),
            Interlace = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
            BitRate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),
            Profile = new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036"),
            CleanPoint = new Guid("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a"),
            Async = new Guid("f81a699a-649a-497d-8c73-29f8fed6ad7a"),
            AsyncUnlock = new Guid("e5666d6b-3422-4eb6-a421-da7db1f8e207"),
            LowLatency = new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee"),
            RateControl = new Guid("1c0608e9-370c-4710-8a58-cb6181c42423"),
            MeanBitRate = new Guid("f7222374-2144-4815-b550-a37f8e12ee52"),
            GopSize = new Guid("95f31b26-95a4-41aa-9303-246a7fc6eef1"),
            BPictures = new Guid("8d390aac-dc5c-4200-b57f-814d04babab2"),
            ForceKey = new Guid("398c1b98-8353-475a-9ef2-8f265d260345"),
            QualityVsSpeed = new Guid("98332df8-03cd-476b-89fa-3f9e442dec9f");
    }
}

