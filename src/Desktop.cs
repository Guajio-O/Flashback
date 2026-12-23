using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Flashback
{
    // 单线程使用。DXGI 获取的图像经 GPU 缩放、转为 BT.709 有限范围 NV12 后才读回。
    // 若当前会话、显示器旋转方向或驱动不支持桌面复制，则使用普通桌面 DC。
    public sealed unsafe class Desktop : IDisposable
    {
        readonly int width, height, size;
        readonly bool cursor;
        readonly string deviceName;
        readonly byte[] last;
        Rectangle bounds;
        bool ready, disposed, pointerVisible;
        long retryAfter;
        Dib dib;
        PointerOverlay overlay;
        Duplication dx;
        public string Backend { get; private set; }

        public Desktop(Screen screen, int width, int height, bool cursor)
        {
            if (screen == null) throw new ArgumentNullException("screen");
            CheckSize(width, height);
            this.width = width;
            this.height = height;
            this.cursor = cursor;
            deviceName = screen.DeviceName;
            bounds = screen.Bounds;
            size = checked(width * height * 3 / 2);
            last = new byte[size];
            if (cursor) overlay = new PointerOverlay();
            TryDuplication();
        }

        static void CheckSize(int w, int h)
        {
            if (w < 2 || h < 2 || w > 16384 || h > 16384 || ((w | h) & 1) != 0)
                throw new ArgumentOutOfRangeException("width", "NV12 的宽和高必须为正偶数。");
        }

        static long Now { get { return System.Diagnostics.Stopwatch.GetTimestamp(); } }

        void Fallback(int seconds)
        {
            if (dx != null) dx.Dispose();
            dx = null;
            retryAfter = Now + System.Diagnostics.Stopwatch.Frequency * seconds;
            Backend = "GDI";
        }

        void TryDuplication()
        {
            try
            {
                dx = new Duplication(deviceName, width, height);
                bounds = dx.Bounds;
                ready = pointerVisible = false;
                Backend = "DXGI + D3D11";
                if (dib != null) { dib.Dispose(); dib = null; }
            }
            catch (NotSupportedException) { Fallback(30); }
            catch (ExternalException) { Fallback(5); }
            catch (DllNotFoundException) { Fallback(60); }
            catch (EntryPointNotFoundException) { Fallback(60); }
        }

        public void Grab(byte[] nv12)
        {
            if (disposed) throw new ObjectDisposedException("Desktop");
            if (nv12 == null || nv12.Length < size) throw new ArgumentException("NV12 缓冲区不足。");
            if (dx == null && Now >= retryAfter) TryDuplication();
            if (dx != null)
            {
                try
                {
                    if (dx.Read(last, ready, ref pointerVisible))
                        ready = true;
                    if (ready)
                    {
                        Buffer.BlockCopy(last, 0, nv12, 0, size);
                        if (cursor && pointerVisible) overlay.Paint(nv12, width, height, bounds);
                        return;
                    }
                }
                catch (NotSupportedException) { Fallback(10); }
                catch (ExternalException) { Fallback(2); }
            }
            // 首帧还没有 DXGI 更新时也必须输出完整图像。
            CaptureGdi(nv12);
        }

        void CaptureGdi(byte[] dst)
        {
            if (dib == null) dib = new Dib(width, height);
            bool found = false;
            foreach (Screen s in Screen.AllScreens)
                if (String.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    bounds = s.Bounds;
                    found = true;
                    break;
                }
            if (!found) throw new InvalidOperationException("录制的显示器已断开，请重新选择。");
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) throw new Win32Exception();
            try
            {
                const uint copy = 0x00CC0020, layered = 0x40000000;
                bool ok;
                if (width == bounds.Width && height == bounds.Height)
                    ok = BitBlt(dib.DC, 0, 0, width, height, dc, bounds.Left, bounds.Top, copy | layered)
                      || BitBlt(dib.DC, 0, 0, width, height, dc, bounds.Left, bounds.Top, copy);
                else
                {
                    SetStretchBltMode(dib.DC, 3); // COLORONCOLOR
                    ok = StretchBlt(dib.DC, 0, 0, width, height, dc, bounds.Left, bounds.Top, bounds.Width, bounds.Height, copy | layered)
                      || StretchBlt(dib.DC, 0, 0, width, height, dc, bounds.Left, bounds.Top, bounds.Width, bounds.Height, copy);
                }
                if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取选定的显示器。");
                GdiFlush();
                fixed (byte* d = dst) ConvertRows(dib.Pixels, width * 4, d, d + width * height, width, width, height);
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            if (cursor) overlay.Paint(dst, width, height, bounds);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (dx != null) dx.Dispose();
            if (dib != null) dib.Dispose();
            if (overlay != null) overlay.Dispose();
        }

        // 软件回退和测试共用。源图像为按行自上而下的 BGRA，目标为连续的 Y、交错 UV。
        public static void BgraToNv12(byte[] bgra, int width, int height, byte[] nv12)
        {
            CheckSize(width, height);
            if (bgra == null || bgra.Length < width * height * 4 || nv12 == null || nv12.Length < width * height * 3 / 2)
                throw new ArgumentException("图像缓冲区不足。");
            fixed (byte* s = bgra, d = nv12)
                ConvertRows(s, width * 4, d, d + width * height, width, width, height);
        }

        static void ConvertRows(byte* bgra, int pitch, byte* luma, byte* chroma, int dstPitch, int w, int h)
        {
            // 4:2:0 色度取 2×2 像素均值。系数和为 219/255 和 0，灰阶不会染色。
            for (int y = 0; y < h; y += 2)
            {
                byte* upper = bgra + y * pitch;
                byte* lower = upper + pitch;
                byte* a = luma + y * dstPitch;
                byte* b = a + dstPitch;
                byte* uv = chroma + (y >> 1) * dstPitch;
                for (int x = 0; x < w; x += 2, upper += 8, lower += 8)
                {
                    a[x]   = (byte)((187 * upper[2] + 629 * upper[1] + 63 * upper[0] + 16896) >> 10);
                    a[x+1] = (byte)((187 * upper[6] + 629 * upper[5] + 63 * upper[4] + 16896) >> 10);
                    b[x]   = (byte)((187 * lower[2] + 629 * lower[1] + 63 * lower[0] + 16896) >> 10);
                    b[x+1] = (byte)((187 * lower[6] + 629 * lower[5] + 63 * lower[4] + 16896) >> 10);
                    int red   = upper[2] + upper[6] + lower[2] + lower[6];
                    int green = upper[1] + upper[5] + lower[1] + lower[5];
                    int blue  = upper[0] + upper[4] + lower[0] + lower[4];
                    uv[x]   = (byte)((-103 * red - 347 * green + 450 * blue + 526336) >> 12);
                    uv[x+1] = (byte)(( 450 * red - 409 * green -  41 * blue + 526336) >> 12);
                }
            }
        }

        #region DXGI and Direct3D

        // COM 对象由本类独占，用显式引用计数保证 ReleaseFrame 和释放顺序。
        static T Method<T>(IntPtr instance, int slot) where T : class
        {
            if (instance == IntPtr.Zero) throw new COMException("无效的图形设备。");
            IntPtr entry = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(entry, typeof(T));
        }

        static void Check(int hr)
        {
            if (hr < 0) throw new COMException("图形接口错误 0x" + hr.ToString("X8"), hr);
        }
        static void Drop(ref IntPtr p)
        {
            if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OutputDesc
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public int Left, Top, Right, Bottom, Attached, Rotation;
            public IntPtr Monitor;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FrameInfo
        {
            public long PresentTime, MouseTime;
            public int Accumulated, Coalesced, Protected, MouseX, MouseY, Visible, MetadataBytes, ShapeBytes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct TexDesc
        {
            public int Width, Height, Mips, Layers, Format, Samples, Quality, Usage, Bind, Cpu, Misc;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BufDesc { public int Size, Usage, Bind, Cpu, Misc, Stride; }
        [StructLayout(LayoutKind.Sequential)]
        struct SamplerDesc
        {
            public int Filter, U, V, W;
            public float Bias;
            public int Anisotropy, Comparison;
            public float R, G, B, A, MinLod, MaxLod;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Mapped { public IntPtr Data; public int RowPitch, DepthPitch; }

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
        [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr module, int flags,
            IntPtr levels, int count, int version, out IntPtr device, out int featureLevel, out IntPtr context);
        [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        static extern int D3DCompile(byte[] source, UIntPtr length, IntPtr name, IntPtr macros, IntPtr include,
            string entry, string target, int flags1, int flags2, out IntPtr code, out IntPtr error);

        delegate int Enumerate(IntPtr self, int index, out IntPtr result);
        delegate int OutputDescription(IntPtr self, out OutputDesc description);
        delegate int DuplicateOutput(IntPtr self, IntPtr device, out IntPtr result);
        delegate int Acquire(IntPtr self, int ms, out FrameInfo info, out IntPtr resource);
        delegate int ReleaseFrame(IntPtr self);
        delegate void GetTextureDesc(IntPtr self, out TexDesc d);
        delegate int CreateTexture(IntPtr self, ref TexDesc d, IntPtr initial, out IntPtr resource);
        delegate int CreateBuffer(IntPtr self, ref BufDesc d, IntPtr initial, out IntPtr resource);
        delegate int CreateView(IntPtr self, IntPtr resource, IntPtr d, out IntPtr view);
        delegate int CreateSampler(IntPtr self, ref SamplerDesc d, out IntPtr sampler);
        delegate int CreateShader(IntPtr self, IntPtr bytes, UIntPtr count, IntPtr linkage, out IntPtr shader);
        delegate IntPtr BlobData(IntPtr self);
        delegate UIntPtr BlobSize(IntPtr self);
        delegate void SetShader(IntPtr self, IntPtr shader, IntPtr classes, int n);
        delegate void SetResource(IntPtr self, int start, int count, ref IntPtr handle);
        delegate void SetUav(IntPtr self, int start, int count, ref IntPtr handle, IntPtr initial);
        delegate void Dispatch(IntPtr self, int x, int y, int z);
        delegate void CopyResource(IntPtr self, IntPtr target, IntPtr source);
        delegate int Map(IntPtr self, IntPtr buffer, int sub, int flags, int options, out Mapped mapped);
        delegate void Unmap(IntPtr self, IntPtr buffer, int sub);

        sealed class Duplication : IDisposable
        {
            public Rectangle Bounds { get; private set; }
            IntPtr device, context, output;
            Acquire acquire;
            ReleaseFrame release;
            GetTextureDesc desc;
            Converter converter;
            static Guid texId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

            public Duplication(string name, int w, int h)
            {
                IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, mon = IntPtr.Zero, mon1 = IntPtr.Zero;
                Guid factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                Guid outputId = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
                try
                {
                    Check(CreateDXGIFactory1(ref factoryId, out factory));
                    Enumerate adapters = Method<Enumerate>(factory, 12);
                    for (int a = 0; adapters(factory, a, out adapter) >= 0; a++)
                    {
                        Enumerate monitors = Method<Enumerate>(adapter, 7);
                        for (int i = 0; monitors(adapter, i, out mon) >= 0; i++)
                        {
                            OutputDesc d;
                            if (Method<OutputDescription>(mon, 7)(mon, out d) >= 0 && d.Attached != 0 &&
                                String.Equals(name, d.Name, StringComparison.OrdinalIgnoreCase))
                            {
                                if (d.Rotation > 1) throw new NotSupportedException();
                                Bounds = Rectangle.FromLTRB(d.Left, d.Top, d.Right, d.Bottom);
                                Check(Marshal.QueryInterface(mon, ref outputId, out mon1));
                                int level;
                                Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out level, out context));
                                if (level < 0xb000) throw new NotSupportedException();
                                Check(Method<DuplicateOutput>(mon1, 22)(mon1, device, out output));
                                acquire = Method<Acquire>(output, 8);
                                release = Method<ReleaseFrame>(output, 14);
                                converter = new Converter(device, context, Bounds.Width, Bounds.Height, w, h);
                                return;
                            }
                            Drop(ref mon);
                        }
                        Drop(ref adapter);
                    }
                    throw new NotSupportedException();
                }
                catch { Dispose(); throw; }
                finally { Drop(ref mon1); Drop(ref mon); Drop(ref adapter); Drop(ref factory); }
            }

            public bool Read(byte[] dst, bool haveImage, ref bool pointer)
            {
                FrameInfo info;
                IntPtr resource, texture = IntPtr.Zero;
                int hr = acquire(output, 1, out info, out resource);
                if (hr == unchecked((int)0x887a0027)) return false;
                Check(hr);
                try
                {
                    if (info.MouseTime != 0) pointer = info.Visible != 0;
                    // 只有硬件光标在移动时，桌面底图无需重复读回。
                    if (haveImage && info.PresentTime == 0) return false;
                    Check(Marshal.QueryInterface(resource, ref texId, out texture));
                    if (desc == null) desc = Method<GetTextureDesc>(texture, 10);
                    TexDesc td;
                    desc(texture, out td);
                    if (td.Width != Bounds.Width || td.Height != Bounds.Height || td.Format != 87)
                        throw new NotSupportedException();
                    converter.Render(texture, dst);
                    return true;
                }
                finally
                {
                    Drop(ref texture);
                    Drop(ref resource);
                    Check(release(output));
                }
            }

            public void Dispose()
            {
                if (converter != null) converter.Dispose();
                Drop(ref output);
                Drop(ref context);
                Drop(ref device);
            }
        }

        // 一个线程处理 4×2 像素，按 32 位整数组装 8 个 Y 和 4 个 UV，避免写冲突。
        sealed class Converter : IDisposable
        {
            const string Shader = @"
Texture2D<float4> picture : register(t0);
SamplerState filtering : register(s0);
RWStructuredBuffer<uint> outputData : register(u0);
float3 rgb(uint x, uint y) {
    return picture.SampleLevel(filtering, (float2(x,y)+0.5)/float2(WIDTH,HEIGHT), 0).rgb;
}
uint luma(float3 c) { return (uint)round(16.0 + dot(c, float3(46.5594,156.6288,15.8118))); }
[numthreads(8,8,1)]
void main(uint3 id : SV_DispatchThreadID) {
    uint x=id.x*4, y=id.y*2;
    if (x >= WIDTH || y >= HEIGHT) return;
    uint a=0, b=0, uv=0;
    [unroll] for (uint i=0; i<2; i++) {
        uint p=x+2*i;
        float3 aa=rgb(p,y), ab=rgb(p+1,y), ba=rgb(p,y+1), bb=rgb(p+1,y+1);
        a |= (luma(aa) | (luma(ab)<<8)) << (16*i);
        b |= (luma(ba) | (luma(bb)<<8)) << (16*i);
        float3 avg=(aa+ab+ba+bb)*0.25;
        uint u=(uint)round(128.0+dot(avg,float3(-25.6642,-86.3358,112)));
        uint v=(uint)round(128.0+dot(avg,float3(112,-101.7303,-10.2697)));
        uv |= (u | (v<<8)) << (16*i);
    }
    uint stride=(WIDTH+3)/4;
    outputData[y*stride+id.x]=a;
    outputData[(y+1)*stride+id.x]=b;
    outputData[(HEIGHT+id.y)*stride+id.x]=uv;
}";
            readonly IntPtr context;
            readonly int width, height, pitch, bytes;
            IntPtr texture, srv, sampler, shader, target, uav, staging;
            CopyResource copy;
            Dispatch dispatch;
            Map map;
            Unmap unmap;
            SetResource setSrv;
            SetUav setUav;

            public Converter(IntPtr device, IntPtr ctx, int sourceWidth, int sourceHeight, int w, int h)
            {
                context = ctx;
                width = w;
                height = h;
                pitch = (w + 3) & ~3;
                bytes = checked(pitch * h * 3 / 2);
                IntPtr code = IntPtr.Zero, error = IntPtr.Zero;
                try
                {
                    TexDesc td = new TexDesc { Width = sourceWidth, Height = sourceHeight, Mips = 1, Layers = 1,
                        Format = 87, Samples = 1, Bind = 8 };
                    Check(Method<CreateTexture>(device, 5)(device, ref td, IntPtr.Zero, out texture));
                    Check(Method<CreateView>(device, 7)(device, texture, IntPtr.Zero, out srv));
                    BufDesc bd = new BufDesc { Size = bytes, Bind = 128, Misc = 0x40, Stride = 4 };
                    CreateBuffer create = Method<CreateBuffer>(device, 3);
                    Check(create(device, ref bd, IntPtr.Zero, out target));
                    Check(Method<CreateView>(device, 8)(device, target, IntPtr.Zero, out uav));
                    bd = new BufDesc { Size = bytes, Usage = 3, Cpu = 0x20000 };
                    Check(create(device, ref bd, IntPtr.Zero, out staging));
                    SamplerDesc sd = new SamplerDesc { Filter = 0x15, U = 3, V = 3, W = 3, Anisotropy = 1, Comparison = 1, MaxLod = 1 };
                    Check(Method<CreateSampler>(device, 23)(device, ref sd, out sampler));
                    byte[] source = Encoding.ASCII.GetBytes("#define WIDTH " + w + "\n#define HEIGHT " + h + "\n" + Shader);
                    int hr = D3DCompile(source, (UIntPtr)source.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, "main", "cs_5_0", 0, 0, out code, out error);
                    if (hr < 0 && error != IntPtr.Zero) throw new COMException(Marshal.PtrToStringAnsi(Method<BlobData>(error, 3)(error)), hr);
                    Check(hr);
                    Check(Method<CreateShader>(device, 18)(device, Method<BlobData>(code, 3)(code),
                        Method<BlobSize>(code, 4)(code), IntPtr.Zero, out shader));
                    Method<SetShader>(ctx, 69)(ctx, shader, IntPtr.Zero, 0);
                    Method<SetResource>(ctx, 70)(ctx, 0, 1, ref sampler);
                    setSrv = Method<SetResource>(ctx, 67);
                    setUav = Method<SetUav>(ctx, 68);
                    copy = Method<CopyResource>(ctx, 47);
                    dispatch = Method<Dispatch>(ctx, 41);
                    map = Method<Map>(ctx, 14);
                    unmap = Method<Unmap>(ctx, 15);
                }
                catch { Dispose(); throw; }
                finally { Drop(ref code); Drop(ref error); }
            }

            public void Render(IntPtr src, byte[] result)
            {
                IntPtr nil = IntPtr.Zero;
                copy(context, texture, src);
                setSrv(context, 0, 1, ref srv);
                setUav(context, 0, 1, ref uav, IntPtr.Zero);
                dispatch(context, (width + 31) / 32, (height + 15) / 16, 1);
                setSrv(context, 0, 1, ref nil);
                setUav(context, 0, 1, ref nil, IntPtr.Zero);
                copy(context, staging, target);
                Mapped m;
                Check(map(context, staging, 0, 1, 0, out m));
                try
                {
                    if (pitch == width) Marshal.Copy(m.Data, result, 0, bytes);
                    else for (int y = 0; y < height * 3 / 2; y++)
                        Marshal.Copy(IntPtr.Add(m.Data, pitch * y), result, y * width, width);
                }
                finally { unmap(context, staging, 0); }
            }

            public void Dispose()
            {
                Drop(ref staging); Drop(ref uav); Drop(ref target); Drop(ref shader);
                Drop(ref sampler); Drop(ref srv); Drop(ref texture);
            }
        }
        #endregion

        #region GDI and cursor
        [StructLayout(LayoutKind.Sequential)]
        struct BitmapInfo
        {
            public int Size, Width, Height;
            public short Planes, Bpp;
            public int Compression, ImageSize, XRes, YRes, Used, Important;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct CursorInfo { public int Size, Flags; public IntPtr Handle; public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct IconInfo { public int Icon, X, Y; public IntPtr Mask, Color; }
        [StructLayout(LayoutKind.Sequential)]
        struct BitmapData { public int Type, Width, Height, Stride; public short Planes, Bpp; public IntPtr Bits; }
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] static extern int GetBitmapInfo(IntPtr obj, int size, out BitmapData info);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll", SetLastError = true)] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, int usage, out IntPtr data, IntPtr section, int offset);
        [DllImport("gdi32.dll", SetLastError = true)] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll", SetLastError = true)] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint op);
        [DllImport("gdi32.dll", SetLastError = true)] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint op);

        sealed class Dib : IDisposable
        {
            public IntPtr DC;
            public byte* Pixels;
            IntPtr image, previous;
            public Dib(int w, int h)
            {
                DC = CreateCompatibleDC(IntPtr.Zero);
                if (DC == IntPtr.Zero) throw new Win32Exception();
                try
                {
                    BitmapInfo info = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, Bpp = 32 };
                    IntPtr ptr;
                    image = CreateDIBSection(DC, ref info, 0, out ptr, IntPtr.Zero, 0);
                    if (image == IntPtr.Zero || ptr == IntPtr.Zero) throw new Win32Exception();
                    previous = SelectObject(DC, image);
                    if (previous == IntPtr.Zero) throw new Win32Exception();
                    Pixels = (byte*)ptr;
                }
                catch { Dispose(); throw; }
            }
            public void Dispose()
            {
                if (DC == IntPtr.Zero) return;
                if (previous != IntPtr.Zero) SelectObject(DC, previous);
                if (image != IntPtr.Zero) DeleteObject(image);
                DeleteDC(DC);
                DC = IntPtr.Zero;
                Pixels = null;
            }
        }

        // 仅还原指针覆盖的小块区域。直接在输出副本上叠加，静态桌面不会留下残影。
        sealed class PointerOverlay : IDisposable
        {
            const int Side = 260;
            Dib patch;
            IntPtr handle;
            int hotX, hotY, iconW, iconH;

            static byte Clamp(int value) { return (byte)(value < 0 ? 0 : value > 255 ? 255 : value); }

            bool GetSize(IntPtr h)
            {
                if (handle == h) return true;
                IconInfo icon;
                if (!GetIconInfo(h, out icon)) return false;
                try
                {
                    BitmapData d;
                    bool mono = icon.Color == IntPtr.Zero;
                    if (GetBitmapInfo(mono ? icon.Mask : icon.Color, Marshal.SizeOf(typeof(BitmapData)), out d) == 0) return false;
                    iconW = d.Width;
                    iconH = mono ? d.Height / 2 : d.Height;
                    hotX = icon.X;
                    hotY = icon.Y;
                    handle = h;
                    return true;
                }
                finally
                {
                    if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
                    if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
                }
            }

            public void Paint(byte[] dst, int w, int h, Rectangle bounds)
            {
                CursorInfo cursor = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
                if (!GetCursorInfo(ref cursor) || (cursor.Flags & 1) == 0 || cursor.Handle == IntPtr.Zero || !GetSize(cursor.Handle)) return;
                int x = (cursor.X - bounds.Left - hotX) * w / bounds.Width;
                int y = (cursor.Y - bounds.Top - hotY) * h / bounds.Height;
                int iw = Math.Max(1, Math.Min(256, iconW * w / bounds.Width));
                int ih = Math.Max(1, Math.Min(256, iconH * h / bounds.Height));
                int left = Math.Max(0, x & ~1), top = Math.Max(0, y & ~1);
                int rw = Math.Min(w, (x + iw + 1) & ~1) - left;
                int rh = Math.Min(h, (y + ih + 1) & ~1) - top;
                if (rw <= 0 || rh <= 0 || rw > Side || rh > Side) return;
                if (patch == null) patch = new Dib(Side, Side);
                fixed (byte* d = dst)
                {
                    byte* lum = d + top * w + left;
                    byte* uv = d + h * w + top / 2 * w + left;
                    for (int j = 0; j < rh; j++)
                    {
                        byte* p = patch.Pixels + j * Side * 4;
                        for (int i = 0; i < rw; i++, p += 4)
                        {
                            int l = (lum[j * w + i] - 16) * 298 + 128;
                            int k = (j / 2) * w + (i & ~1);
                            int u = uv[k] - 128, v = uv[k+1] - 128;
                            p[0] = Clamp((l + 541 * u) >> 8);
                            p[1] = Clamp((l - 55 * u - 136 * v) >> 8);
                            p[2] = Clamp((l + 459 * v) >> 8);
                            p[3] = 255;
                        }
                    }
                    if (!DrawIconEx(patch.DC, x - left, y - top, cursor.Handle, iw, ih, 0, IntPtr.Zero, 3)) return;
                    GdiFlush();
                    ConvertRows(patch.Pixels, Side * 4, lum, uv, w, rw, rh);
                }
            }

            public void Dispose() { if (patch != null) patch.Dispose(); }
        }
        #endregion
    }
}
