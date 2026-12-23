using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Flashback
{
    // 每个声源使用自己的工作线程，所有 WASAPI 对象均在该线程创建和释放。
    public sealed class AudioSource : IDisposable
    {
        const long Second = 10000000L;
        const int OutputRate = 48000;
        readonly bool microphone;
        readonly string endpointId;
        readonly object gate = new object();
        volatile bool stopping;
        Thread worker;

        public AudioSource(bool mic, string deviceId)
        {
            microphone = mic;
            endpointId = deviceId;
        }

        public static Dictionary<string, string> Devices(bool mic)
        {
            var devices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IDeviceEnumerator enumerator = null;
            IDevices list = null;
            try
            {
                enumerator = (IDeviceEnumerator)new MMDeviceEnumerator();
                enumerator.EnumAudioEndpoints(mic ? 1 : 0, 1, out list);
                int count;
                list.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IDevice device = null;
                    IProperties props = null;
                    IntPtr id = IntPtr.Zero;
                    PropVariant name = new PropVariant();
                    try
                    {
                        list.Item(i, out device);
                        device.GetId(out id);
                        string key = Marshal.PtrToStringUni(id);
                        if (String.IsNullOrEmpty(key)) continue;
                        devices[key] = key;
                        device.OpenPropertyStore(0, out props);
                        PropertyKey friendlyName = new PropertyKey
                        {
                            fmtId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
                            pid = 14
                        };
                        props.GetValue(ref friendlyName, out name);
                        if (name.type == 31 && name.text != IntPtr.Zero)
                            devices[key] = Marshal.PtrToStringUni(name.text);
                    }
                    catch (COMException) { } // 枚举期间设备可能已被拔出。
                    finally
                    {
                        PropVariantClear(ref name);
                        Marshal.FreeCoTaskMem(id);
                        Release(props);
                        Release(device);
                    }
                }
            }
            catch (COMException) { } // 音频服务未运行时仍可录制无声视频。
            finally { Release(list); Release(enumerator); }
            return devices;
        }

        public void Start(Action<long, float[]> onSamples, Action<string> onError)
        {
            if (onSamples == null) throw new ArgumentNullException("onSamples");
            lock (gate)
            {
                if (stopping) throw new ObjectDisposedException("AudioSource");
                if (worker != null) throw new InvalidOperationException("声源已经启动。");
                worker = new Thread(delegate()
                {
                    try { Run(onSamples); }
                    catch (Exception e)
                    {
                        if (stopping || onError == null) return;
                        string message;
                        switch (unchecked((uint)e.HResult))
                        {
                            case 0x80070005:
                                message = microphone ? "请在 Windows 隐私设置中允许桌面应用访问麦克风。" : "无法访问所选播放设备。";
                                break;
                            case 0x88890004:
                            case 0x80070490:
                                message = "找不到设备或设备已断开，请重新选择设备后启动缓存。";
                                break;
                            case 0x8889000A: message = "设备被其他应用独占。"; break;
                            case 0x88890010: message = "Windows 音频服务未运行。"; break;
                            default: message = e.Message; break;
                        }
                        try { onError((microphone ? "麦克风" : "系统声音") + "录制失败，" + message); }
                        catch (Exception) { } // 用户退出时界面可能已经关闭。
                    }
                });
                worker.IsBackground = true;
                worker.Name = microphone ? "WASAPI Microphone" : "WASAPI Loopback";
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
        }

        public void Dispose()
        {
            Thread current;
            lock (gate) { stopping = true; current = worker; }
            if (current != null && current != Thread.CurrentThread) current.Join();
        }

        static long Now()
        {
            long t = Stopwatch.GetTimestamp();
            return (t / Stopwatch.Frequency) * Second + t % Stopwatch.Frequency * Second / Stopwatch.Frequency;
        }

        void Run(Action<long, float[]> onSamples)
        {
            IDeviceEnumerator enumerator = null;
            IDevice device = null;
            IAudioClient client = null;
            ICapture capture = null;
            IntPtr format = IntPtr.Zero;
            bool started = false;
            try
            {
                enumerator = (IDeviceEnumerator)new MMDeviceEnumerator();
                if (String.IsNullOrEmpty(endpointId))
                    enumerator.GetDefaultAudioEndpoint(microphone ? 1 : 0, 0, out device);
                else
                    enumerator.GetDevice(endpointId, out device);
                int flow;
                ((IEndpoint)device).GetDataFlow(out flow);
                if (flow != (microphone ? 1 : 0)) throw new InvalidOperationException("设备类型不匹配。");
                Guid clientId = typeof(IAudioClient).GUID;
                device.Activate(ref clientId, 23, IntPtr.Zero, out client);
                client.GetMixFormat(out format);
                var converter = new Converter(format);
                const int Loopback = 0x20000;
                client.Initialize(0, microphone ? 0 : Loopback, Second / 5, 0, format, IntPtr.Zero);
                Guid captureId = typeof(ICapture).GUID;
                client.GetService(ref captureId, out capture);
                if (stopping) return;
                client.Start();
                started = true;
                long expected = -1;
                while (!stopping)
                {
                    int available;
                    capture.GetNextPacketSize(out available);
                    if (available <= 0) { Thread.Sleep(8); continue; }
                    IntPtr data;
                    int frames, flags;
                    long devicePosition, stamp;
                    capture.GetBuffer(out data, out frames, out flags, out devicePosition, out stamp);
                    if (frames == 0) continue;
                    float[] samples;
                    try
                    {
                        // WASAPI 的 QPC 时间戳已经是 100 ns 单位，表示首帧的采集时间。
                        long now = Now();
                        long duration = frames * Second / converter.InputRate;
                        bool gap = (flags & 1) != 0;
                        if ((flags & 4) != 0 || stamp <= 0 || stamp > now + Second / 10 || stamp < now - 2 * Second)
                        {
                            stamp = now - duration;
                            if (!gap && expected >= 0 && Math.Abs(expected - stamp) < Second / 25) stamp = expected;
                        }
                        if (expected >= 0 && Math.Abs(stamp - expected) > Second / 200) gap = true;
                        expected = stamp + duration;
                        samples = converter.Convert(data, frames, (flags & 2) != 0, gap, ref stamp);
                    }
                    finally { capture.ReleaseBuffer(frames); }
                    if (!stopping && samples.Length > 0) onSamples(stamp, samples);
                }
            }
            finally
            {
                if (started) { try { client.Stop(); } catch (COMException) { } }
                Release(capture);
                Release(client);
                Marshal.FreeCoTaskMem(format);
                Release(device);
                Release(enumerator);
            }
        }

        // 解析 WAVEFORMATEX / WAVEFORMATEXTENSIBLE，先降混再以连续的分数相位重采样。
        internal sealed class Converter
        {
            public readonly int InputRate;
            readonly int channels, stride, width;
            readonly bool ieee;
            readonly float[] left, right;
            float[] scratch = new float[0];
            float previousLeft, previousRight;
            long phase;

            public Converter(IntPtr format)
            {
                int tag = (ushort)Marshal.ReadInt16(format);
                channels = (ushort)Marshal.ReadInt16(format, 2);
                InputRate = Marshal.ReadInt32(format, 4);
                stride = (ushort)Marshal.ReadInt16(format, 12);
                int bits = (ushort)Marshal.ReadInt16(format, 14);
                width = bits / 8;
                uint mask = 0;
                if (tag == 0xfffe && (ushort)Marshal.ReadInt16(format, 16) >= 22)
                {
                    mask = (uint)Marshal.ReadInt32(format, 20);
                    Guid id = (Guid)Marshal.PtrToStructure(IntPtr.Add(format, 24), typeof(Guid));
                    if (id == new Guid("00000001-0000-0010-8000-00aa00389b71")) tag = 1;
                    if (id == new Guid("00000003-0000-0010-8000-00aa00389b71")) tag = 3;
                }
                ieee = tag == 3;
                if (channels < 1 || channels > 32 || InputRate < 1000 || InputRate > 768000 ||
                    stride < width * channels || bits % 8 != 0 ||
                    (ieee ? width != 4 && width != 8 : tag != 1 || width < 1 || width > 4))
                    throw new NotSupportedException("请将设备的默认格式设为 48 kHz、16 位或 24 位 PCM。");

                left = new float[channels];
                right = new float[channels];
                if (channels == 1) { left[0] = right[0] = 1; return; }
                if (mask == 0 && channels == 4) mask = 0x33; // 四声道
                if (mask == 0 && channels == 5) mask = 0x37; // 5.0
                if (mask == 0 && channels == 8) mask = 0x63f; // 7.1
                for (int i = 0; i < channels; ++i)
                {
                    uint speaker = mask == 0 ? 1u << i : mask & (0u - mask);
                    mask &= ~speaker;
                    switch (speaker)
                    {
                        case 1: left[i] = 1; break;
                        case 2: right[i] = 1; break;
                        case 4: left[i] = right[i] = 0.7071f; break;
                        case 8: left[i] = right[i] = 0.25f; break;
                        case 16: case 64: case 512: case 4096: case 32768: left[i] = 0.7071f; break;
                        case 32: case 128: case 1024: case 16384: case 131072: right[i] = 0.7071f; break;
                        default: left[i] = right[i] = 0.5f; break;
                    }
                }
            }

            static float Limit(float value)
            {
                return value < -1 ? -1 : value > 1 ? 1 : Single.IsNaN(value) ? 0 : value;
            }

            unsafe float Read(byte* p)
            {
                if (ieee) return width == 4 ? *(float*)p : (float)(*(double*)p);
                switch (width)
                {
                    case 1: return (p[0] - 128) / 128f;
                    case 2: return *(short*)p / 32768f;
                    case 3: return (p[0] << 8 | p[1] << 16 | p[2] << 24) / 2147483648f;
                    default: return *(int*)p / 2147483648f;
                }
            }

            public unsafe float[] Convert(IntPtr data, int frames, bool silent, bool gap, ref long stamp)
            {
                if (gap) { phase = 0; previousLeft = previousRight = 0; }
                int size = checked(frames * 2);
                if (size == 0) return new float[0];
                if (InputRate != OutputRate && scratch.Length < size) scratch = new float[size];
                float[] input = InputRate == OutputRate ? new float[size] : scratch;
                if (silent || data == IntPtr.Zero) Array.Clear(input, 0, size);
                else if (channels == 2 && ieee && stride == 8)
                {
                    Marshal.Copy(data, input, 0, size);
                    for (int i = 0; i < size; ++i) input[i] = Limit(input[i]);
                }
                else
                {
                    byte* src = (byte*)data;
                    for (int i = 0; i < size; i += 2, src += stride)
                    {
                        float l = 0, r = 0;
                        for (int c = 0; c < channels; c++)
                        {
                            float sample = Read(src + c * width);
                            l += left[c] * sample;
                            r += right[c] * sample;
                        }
                        input[i] = Limit(l);
                        input[i + 1] = Limit(r);
                    }
                }
                if (InputRate == OutputRate) return input;

                // 输出首个样本有可能位于上一包的末帧与本包的首帧之间。
                stamp += phase * Second / ((long)InputRate * OutputRate);
                long limit = (frames - 1L) * OutputRate;
                int count = phase > limit ? 0 : checked((int)((limit - phase) / InputRate + 1));
                float[] output = new float[2 * count];
                for (int i = 0; i < count * 2; i += 2, phase += InputRate)
                {
                    int frame = (int)((phase + OutputRate - 1) / OutputRate);
                    int k = frame * 2;
                    float back = (float)(frame * (long)OutputRate - phase) / OutputRate;
                    float l = k == 0 ? previousLeft : input[k - 2];
                    float r = k == 0 ? previousRight : input[k - 1];
                    output[i] = input[k] + back * (l - input[k]);
                    output[i + 1] = input[k + 1] + back * (r - input[k + 1]);
                }
                phase -= (long)frames * OutputRate;
                previousLeft = input[size - 2];
                previousRight = input[size - 1];
                return output;
            }
        }

        static void Release(object instance)
        {
            if (instance != null) Marshal.ReleaseComObject(instance);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey { public Guid fmtId; public int pid; }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant
        {
            [FieldOffset(0)] public ushort type;
            [FieldOffset(8)] public IntPtr text;
        }
        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PropVariant value);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int state, out IDevices list);
            void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevices
        {
            void GetCount(out int count);
            void Item(int index, out IDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice
        {
            void Activate(ref Guid type, int ctx, IntPtr options, out IAudioClient client);
            void OpenPropertyStore(int access, out IProperties properties);
            void GetId(out IntPtr id);
        }
        [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEndpoint { void GetDataFlow(out int flow); }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IProperties
        {
            void GetCount(out int count);
            void GetAt(int index, out PropertyKey key);
            void GetValue(ref PropertyKey key, out PropVariant value);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            void Initialize(int shareMode, int flags, long buffer, long period, IntPtr format, IntPtr session);
            void GetBufferSize(out int frames);
            void GetStreamLatency(out long delay);
            void GetCurrentPadding(out int frames);
            void IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
            void GetMixFormat(out IntPtr format);
            void GetDevicePeriod(out long normal, out long min);
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            void GetService(ref Guid type, out ICapture capture);
        }
        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICapture
        {
            void GetBuffer(out IntPtr data, out int frames, out int flags, out long position, out long qpc);
            void ReleaseBuffer(int frames);
            void GetNextPacketSize(out int frames);
        }
    }
}
