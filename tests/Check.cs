using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

class Check
{
    static readonly Guid Major = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid Sub = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid Video = Code(0x73646976);
    static readonly Guid Audio = Code(0x73647561);
    static readonly Guid Frame = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
    static readonly Guid Fps = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    static readonly Guid Channels = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid Rate = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid Bits = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static Guid Code(int n) {return new Guid(n.ToString("x8")+"-0000-0010-8000-00aa00389b71");}
    static readonly IntPtr Z = IntPtr.Zero;
    static int videos,audios,aacs,failed;

    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr ptr,int code);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int mode);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int MFCreateSourceReaderFromURL(string url, IntPtr attr,out IntPtr reader);
    static void HR(int hr) {if(hr<0) Marshal.ThrowExceptionForHR(hr);}
    static void Drop(IntPtr p) {if(p!=Z) Marshal.Release(p);}
    static T V<T>(IntPtr obj,int ix) where T : class {
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),IntPtr.Size*ix),typeof(T));
    }
    delegate int IsSelected(IntPtr self,int stream,out int yes);
    delegate int Select(IntPtr self,int stream,int yes);
    delegate int Native(IntPtr self,int stream,int index,out IntPtr mt);
    delegate int Current(IntPtr self,int stream,out IntPtr mt);
    delegate int SetCurrent(IntPtr self,int stream,IntPtr reserve,IntPtr mt);
    delegate int GetGuid(IntPtr self,ref Guid key,out Guid value);
    delegate int Get32(IntPtr self,ref Guid key,out int value);
    delegate int Get64(IntPtr self,ref Guid key,out long value);
    delegate int SetGuid(IntPtr self,ref Guid key,ref Guid value);
    delegate int Read(IntPtr self,int index,int control,out int actual,out int flags,out long timestamp,out IntPtr sample);
    delegate int Duration(IntPtr self,out long duration);
    delegate int Contiguous(IntPtr self,out IntPtr buffer);
    delegate int Lock(IntPtr self,out IntPtr p,out int max,out int len);
    delegate int Unlock(IntPtr self);
    static Guid Id(IntPtr p,Guid key){Guid x; HR(V<GetGuid>(p,10)(p,ref key,out x));return x;}
    static void SetId(IntPtr p,Guid key,Guid x){HR(V<SetGuid>(p,24)(p,ref key,ref x));}
    static int Num(IntPtr p,Guid key){int x;HR(V<Get32>(p,7)(p,ref key,out x));return x;}
    static long Pair(IntPtr p,Guid key){long x;return V<Get64>(p,8)(p,ref key,out x)<0?0:x;}
    static string Codec(Guid id) {
        if(id==Code(0x1610)) return "AAC";
        if(id==Code(1)) return "PCM";
        if(id==Code(3)) return "Float";
        var bytes=id.ToByteArray();
        return bytes[0] >= 32 ? System.Text.Encoding.ASCII.GetString(bytes,0,4) : id.ToString().Substring(0,8);
    }

    static unsafe void Decode(IntPtr reader,int i,Guid major) {
        bool video=major==Video;
        HR(V<Select>(reader,4)(reader,-2,0));
        HR(V<Select>(reader,4)(reader,i,1));
        IntPtr mt=Z;
        int w=0,h=0,ch=0,sr=0,bits=0;
        double fps=0;
        try {
            HR(MFCreateMediaType(out mt));
            SetId(mt,Major,major);
            SetId(mt,Sub,video?Code(0x3231564e):Code(1));
            HR(V<SetCurrent>(reader,7)(reader,i,Z,mt));
            Drop(mt);mt=Z;
            HR(V<Current>(reader,6)(reader,i,out mt));
            if(video) {
                long size=Pair(mt,Frame), speed=Pair(mt,Fps);
                w=(int)(size>>32); h=(int)size;
                fps=(int)speed>0?(speed>>32)/(double)(int)speed:0;
                Console.Write(" -> {0} {1}x{2} ({3:F3} fps)",Codec(Id(mt,Sub)),w,h,fps);
                if(w<1 || h<1) throw new Exception("Missing dimensions");
            } else {
                ch=Num(mt,Channels);sr=Num(mt,Rate);bits=Num(mt,Bits);
                Console.Write(" -> PCM{0} {1}Hz {2}ch",bits,sr,ch);
                if(bits!=16 || ch<1 || sr<1) throw new Exception("Not PCM16");
            }
        } finally {Drop(mt);}
        int count=0,empty=0,minY=255,maxY=0,changed=0,reverse=0;
        long first=0,last=0,end=0,frames=0,prevHash=0;
        double s2=0,peak=0;
        int crosses=0,lastSign=0;
        var read=V<Read>(reader,9);
        for(;;) {
            int actual,flags;
            long ts;
            IntPtr sample=Z;
            try {
                HR(read(reader,i,0,out actual,out flags,out ts,out sample));
                if((flags&1)!=0) throw new Exception("ReadSample error flag");
                if(sample!=Z) {
                    if(actual!=i) throw new Exception("Unexpected track");
                    if(count==0) first=ts;
                    else if(ts<last) reverse++;
                    last=ts;
                    long dt;
                    if(V<Duration>(sample,37)(sample,out dt)<0) dt=0;
                    IntPtr buffer=Z;
                    try {
                        HR(V<Contiguous>(sample,41)(sample,out buffer));
                        int size,len; IntPtr data;
                        HR(V<Lock>(buffer,3)(buffer,out data,out size,out len));
                        try {
                            if(video) {
                                if(len<w*h*3/2) throw new Exception("Short NV12 frame");
                                byte* y=(byte*)data;
                                long hash=0;
                                for(int k=0;k<w*h;k+=Math.Max(1,w*h/4093)) {
                                    minY=Math.Min(minY,y[k]);maxY=Math.Max(maxY,y[k]);
                                    hash=unchecked(hash*1000003+y[k]);
                                }
                                if(count>0&&prevHash!=hash) changed++;
                                prevHash=hash;
                                if(dt<=0&&fps>0) dt=(long)(10000000/fps);
                            } else {
                                if(len%(ch*2)!=0) throw new Exception("Short PCM frame");
                                short* p=(short*)data;
                                for(int k=0;k<len/2;k++) {
                                    double x=p[k]/32768.0;
                                    s2+=x*x;peak=Math.Max(peak,Math.Abs(x));
                                    if(k%ch==0 && Math.Abs(x)>.002) {
                                        int sign=Math.Sign(x);
                                        if(lastSign!=0 && lastSign!=sign) crosses++;
                                        lastSign=sign;
                                    }
                                }
                                frames+=len/(ch*2);
                                if(dt<=0) dt=(len/(ch*2))*10000000L/sr;
                            }
                        } finally {HR(V<Unlock>(buffer,4)(buffer));}
                    } finally {Drop(buffer);}
                    end=Math.Max(end,ts+dt);
                    count++; empty=0;
                } else if(++empty>10000) throw new Exception("ReadSample stalled");
                if((flags&2)!=0) break;
            } finally {Drop(sample);}
        }
        Console.Write(" | decoded={0} start={1:F4}s duration={2:F4}s",count,first/1e7,(end-first)/1e7);
        if(count==0) throw new Exception("No decoded samples");
        if(video) Console.Write(" luma={0}..{1} changed={2}",minY,maxY,changed);
        else Console.Write(" frames={0} pcm={1:F4}s peak={2:F5} rms={3:F5} zeroCrossHz={4:F1}",frames,frames/(double)sr,peak,Math.Sqrt(s2/(ch*frames)),crosses*sr/(2.0*frames));
        if(reverse!=0) throw new Exception("Non-monotonic timestamps: "+reverse);
        Console.WriteLine();
    }

    static int Inspect(string path) {
        int i;
        for(i=0;i<128;i++) {
            IntPtr reader=Z,native=Z;
            try {
                HR(MFCreateSourceReaderFromURL(path,Z,out reader));
                int hr=V<Native>(reader,5)(reader,i,0,out native);
                if(hr==unchecked((int)0xC00D36B3)) break;
                HR(hr);
                var major=Id(native,Major);
                var sub=Id(native,Sub);
                if(major==Video) videos++;
                else if(major==Audio) { audios++; if(Codec(sub)=="AAC") aacs++; }
                int selected;
                HR(V<IsSelected>(reader,3)(reader,i,out selected));
                Console.Write("[{0}{3}] {1}/{2}",i,major==Audio?"audio":major==Video?"video":"other",Codec(sub),selected!=0?" default":"");
                if(major!=Video && major!=Audio) {Console.WriteLine(); continue;}
                try { Decode(reader,i,major); }
                catch(Exception x) { Console.WriteLine(" FAIL 0x{0:X8} {1}",x.HResult,x.Message); failed++; }
            } finally {Drop(native);Drop(reader);}
        }
        Console.WriteLine("streams={0} video={1} audio={2} AAC={3} failed={4}",i,videos,audios,aacs,failed);
        return failed==0 && i>0 ? 0 : 1;
    }

    [MTAThread]
    static int Main(string[] args) {
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        if(args.Length!=1 || !File.Exists(args[0])) { Console.Error.WriteLine("Check.exe path.mp4");return 2; }
        try {
            HR(CoInitializeEx(Z,0));
            try {
                HR(MFStartup(0x20070,0));
                try {return Inspect(Path.GetFullPath(args[0]));}
                finally {MFShutdown();}
            } finally {CoUninitialize();}
        } catch(Exception ex) {Console.WriteLine("ERROR 0x{0:X8} {1}",ex.HResult,ex);return 1;}
    }
}
