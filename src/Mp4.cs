using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Flashback
{
    // 视频样本已经压缩。写 MP4 时传入相同的输入/输出类型，音频才需要 AAC 编码。
    static class Mp4
    {
        [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr dst,int count);
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr dst);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr dst);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size,out IntPtr dst);
        [DllImport("mfreadwrite.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int MFCreateSinkWriterFromURL(string url,IntPtr stream,IntPtr attrs,out IntPtr writer);
        delegate int Plain(IntPtr obj);
        delegate int AttrGuid(IntPtr obj,ref Guid k,ref Guid v);
        delegate int AttrUint(IntPtr obj,ref Guid k,uint v);
        delegate int AttrLong(IntPtr obj,ref Guid k,long v);
        delegate int AttrData(IntPtr obj,ref Guid k,byte[] v,int len);
        delegate int AddStream(IntPtr obj,IntPtr mt,out int stream);
        delegate int InputType(IntPtr obj,int stream,IntPtr mt,IntPtr attrs);
        delegate int Send(IntPtr obj,int stream,IntPtr sample);
        delegate int Access(IntPtr obj,out IntPtr dst,IntPtr max,IntPtr len);
        delegate int Length(IntPtr obj,int n);
        delegate int AddBuf(IntPtr obj,IntPtr buf);
        delegate int Time(IntPtr obj,long n);
        static T Fn<T>(IntPtr p,int i) where T:class {
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p),i*IntPtr.Size),typeof(T));
        }
        static void Check(int hr,string s) { if(hr<0) throw new InvalidOperationException(s+"  (0x"+hr.ToString("X8")+")"); }
        static void Release(IntPtr p) {if (p!=IntPtr.Zero) Marshal.Release(p);}
        public static void Start(){Check(MFStartup(0x20070,0),"无法启动 Windows 媒体组件");}
        public static void Stop(){MFShutdown();}
        static void GuidAttr(IntPtr p,string k,string v) {
            Guid key=new Guid(k),val=new Guid(v);Check(Fn<AttrGuid>(p,24)(p,ref key,ref val),"写入媒体格式失败");
        }
        static void Number(IntPtr p,string k,int v) {
            Guid key=new Guid(k);Check(Fn<AttrUint>(p,21)(p,ref key,(uint)v),"写入媒体参数失败");
        }
        static void Pair(IntPtr p,string k,int a,int b) {
            Guid key=new Guid(k);Check(Fn<AttrLong>(p,22)(p,ref key,((long)a<<32)|(uint)b),"写入媒体尺寸失败");
        }
        static IntPtr Type(string main,string sub) {
            IntPtr p;Check(MFCreateMediaType(out p),"创建媒体类型失败");
            try{
                const string suffix="-0000-0010-8000-00AA00389B71";
                GuidAttr(p,"48eba18e-f8c9-4687-bf11-0a74c9f96a8f",main+suffix);
                GuidAttr(p,"f7e34c9a-42e8-4714-b74b-cb29d72c35e5",sub+suffix);
                return p;
            }catch{Release(p);throw;}
        }
        static int Video(IntPtr writer, Clip c) {
            IntPtr v=Type("73646976",c.Set.Codec=="HEVC"?"43564548":c.Set.Codec=="AV1"?"31305641":"34363248");
            try{
                Pair(v,"1652c33d-d6b2-4012-b834-72030849a37d",c.W,c.H);
                Pair(v,"c459a2e8-3d2c-4e44-b132-fee5156c7bb0",c.Set.Fps,1);
                Pair(v,"c6376a1e-8d0a-4027-be45-6d9a0ad39bb6",1,1);
                Number(v,"e2724bb8-e676-4806-b4b2-a8d6efb44ccd",2);
                Number(v,"20332624-fb0d-4d9e-bd0d-cbf6786c102e",c.Set.Rate*1000000);
                if(c.Header!=null && c.Header.Length>0) {
                    Guid k=new Guid("3C036DE7-3AD0-4C9E-9216-EE6D6AC21CB3");
                    Check(Fn<AttrData>(v,26)(v,ref k,c.Header,c.Header.Length),"视频序列头无效");
                }
                int idx;Check(Fn<AddStream>(writer,3)(writer,v,out idx),"无法添加视频轨，请使用 H.264");
                Check(Fn<InputType>(writer,4)(writer,idx,v,IntPtr.Zero),"无法封装当前视频格式");
                return idx;
            }finally{Release(v);}
        }
        static int Audio(IntPtr writer,int kbps) {
            IntPtr pcm=IntPtr.Zero,aac=IntPtr.Zero;
            try{
                pcm=Type("73647561","00000001");aac=Type("73647561","00001610");
                foreach(IntPtr p in new[]{pcm,aac}){
                    Number(p,"37e48bf5-645e-4c5b-89de-ada9e29b696a",2);
                    Number(p,"5faeeae7-0290-4c31-9e8a-c534f68d9dba",48000);
                    Number(p,"f2deb57f-40fa-4764-aa33-ed4f2d1ff669",16);
                    Number(p,"1aab75c8-cfef-451c-ab95-ac034b8e1731",p==pcm?192000:kbps*125);
                }
                Number(pcm,"322de230-9eeb-43bd-ab7a-ff412251541d",4);
                Number(aac,"BFBABE79-7434-4D1C-94F0-72A3B9E17188",0);
                Number(aac,"7632F0E6-9538-4D61-ACDA-EA29C8C14456",0x29);
                int idx;Check(Fn<AddStream>(writer,3)(writer,aac,out idx),"无法添加 AAC 音轨");
                Check(Fn<InputType>(writer,4)(writer,idx,pcm,IntPtr.Zero),"无法启动 AAC 音频编码");
                return idx;
            }finally{Release(pcm);Release(aac);}
        }
        static void Write(IntPtr writer,int idx,byte[] data,int count,long time,long duration,bool sync) {
            IntPtr b=IntPtr.Zero,s=IntPtr.Zero,dst;
            try {
                Check(MFCreateMemoryBuffer(count,out b),"分配样本内存失败");
                Check(Fn<Access>(b,3)(b,out dst,IntPtr.Zero,IntPtr.Zero),"锁定样本失败");
                try{Marshal.Copy(data,0,dst,count);}finally{Fn<Plain>(b,4)(b);}
                Check(Fn<Length>(b,6)(b,count),"设置样本长度失败");
                Check(MFCreateSample(out s),"创建样本失败");
                Check(Fn<AddBuf>(s,42)(s,b),"添加样本失败");
                Check(Fn<Time>(s,36)(s,time),"设置时间戳失败");
                Check(Fn<Time>(s,38)(s,duration),"设置帧长失败");
                if(sync) Number(s,"9cdf01d8-a0f0-43ba-b077-eaa06cbd728a",1);
                Check(Fn<Send>(writer,6)(writer,idx,s),"写入 MP4 失败，请检查可用空间");
            }finally{Release(s);Release(b);}
        }

        // 在统一的 48 kHz 时间线上读取，音频设备未提供样本的区段保留为静音。
        sealed class Reader {
            readonly Sound[] source;
            int pos;
            readonly long start;
            public Reader(Sound[] input,long first){source=input;start=first;}
            public void Read(short[] dst,int frame,int n){
                Array.Clear(dst,0,n*2);
                while(pos<source.Length){
                    Sound s=source[pos];
                    int a=(int)((s.T-start)*48000/10000000),last=a+s.Pcm.Length/2;
                    if(a>=frame+n)break;
                    int lo=Math.Max(a,frame),hi=Math.Min(last,frame+n);
                    if(hi>lo)Buffer.BlockCopy(s.Pcm,(lo-a)*4,dst,(lo-frame)*4,(hi-lo)*4);
                    if(last>frame+n)break;
                    pos++;
                }
            }
        }
        // 仅扫描容器头，跳过所有 mdat 数据。兼容普通和 64 位长度的 MP4 box。
        struct Box { public long Start,End; }
        static uint Read32(FileStream file){
            return (uint)(file.ReadByte()<<24 | file.ReadByte()<<16 | file.ReadByte()<<8 | file.ReadByte());
        }
        static IEnumerable<Box> Children(FileStream file,Box parent,uint type){
            long pos=parent.Start;
            while(parent.End-pos>=8){
                file.Position=pos;
                long length=Read32(file);
                uint name=Read32(file);
                if(length==1){
                    if(parent.End-pos<16)yield break;
                    length=((long)Read32(file)<<32)|Read32(file);
                }else if(length==0)length=parent.End-pos;
                if(length<file.Position-pos || length>parent.End-pos)yield break;
                pos+=length;
                if(name==type)yield return new Box{Start=file.Position,End=pos};
            }
        }
        static bool IsAudio(FileStream f,Box track){
            foreach(Box media in Children(f,track,0x6D646961)) // mdia
                foreach(Box handler in Children(f,media,0x68646C72)){ // hdlr
                    if(handler.End-handler.Start<12)continue;
                    f.Position=handler.Start+8;
                    return Read32(f)==0x736F756E; // soun
                }
            return false;
        }
        static void SetAudioDefaults(string path,int count){
            using(var file=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
                var headers=new List<Box>();
                foreach(Box movie in Children(file,new Box{End=file.Length},0x6D6F6F76)) // moov
                    foreach(Box track in Children(file,movie,0x7472616B)) // trak
                        if(IsAudio(file,track))
                            foreach(Box header in Children(file,track,0x746B6864))headers.Add(header); // tkhd
                // 不修改无法识别的头。只写各音轨的标志位和 alternate_group，不改数据位置。
                if(headers.Count!=count)return;
                int[] group=new int[count];
                for(int i=0;i<count;i++){
                    if(headers[i].End-headers[i].Start<84)return;
                    file.Position=headers[i].Start;
                    int version=file.ReadByte();
                    if((version!=0 && version!=1) || headers[i].End-headers[i].Start<84+version*12)return;
                    group[i]=34+version*12;
                }
                for(int i=0;i<count;i++){
                    file.Position=headers[i].Start+3;
                    int flags=file.ReadByte();
                    file.Position=headers[i].Start+3;
                    // 各轨均属于影片，只有混音（双独立模式下为系统声）默认启用。
                    file.WriteByte((byte)((flags&~3)|(i==count-1?3:2)));
                    file.Position=headers[i].Start+group[i];
                    file.WriteByte(0);
                    file.WriteByte(1);
                }
            }
        }
        public static void Export(string path,Clip clip){
            IntPtr attrs=IntPtr.Zero,writer=IntPtr.Zero;
            int audioCount=0;
            try{
                Check(MFCreateAttributes(out attrs,4),"创建 MP4 属性失败");
                Number(attrs,"08b845d8-2b74-4afe-9d53-be16d2d5ae4f",1);
                Check(MFCreateSinkWriterFromURL(path,IntPtr.Zero,attrs,out writer),"创建 MP4 失败，请检查保存目录");
                int video=Video(writer,clip);
                bool dual=clip.Set.SystemOn&&clip.Set.MicOn;
                var streams=new List<int>();
                if(dual && clip.Set.Mode!=2)streams.Add(0);
                if(!dual || clip.Set.Mode!=1){
                    if(clip.Set.SystemOn) streams.Add(1);
                    if(clip.Set.MicOn) streams.Add(2);
                }
                int[] ids=streams.ConvertAll(x=>Audio(writer,clip.Set.AudioRate)).ToArray();
                // Windows Media Foundation 反向枚举音轨，最后添加的音轨会被优先播放。
                audioCount=ids.Length;
                Array.Reverse(ids);
                Check(Fn<Plain>(writer,5)(writer),"初始化 MP4 失败");
                long start=clip.Video[0].T;
                int total=(int)(clip.Duration*48000/10000000),i=0,at=0;
                const int block=4096;
                var sys=new Reader(clip.SystemTrack,start);var mic=new Reader(clip.MicTrack,start);
                short[] a=new short[block*2],b=new short[block*2],mix=new short[block*2];
                byte[] bytes=new byte[block*4];
                while(i<clip.Video.Length || (ids.Length>0 && at<total)){
                    long t=(long)at*10000000/48000;
                    if(i<clip.Video.Length && (ids.Length==0 || at>=total || clip.Video[i].T-start<=t)){
                        Frame f=clip.Video[i++];
                        long dt=i==clip.Video.Length?f.D:clip.Video[i].T-f.T;
                        Write(writer,video,f.Data,f.Data.Length,f.T-start,Math.Max(1,dt),f.Key);
                    }else{
                        int n=Math.Min(total-at,block);
                        sys.Read(a,at,n);mic.Read(b,at,n);
                        if(streams[0]==0)for(int j=0;j<n*2;j++){
                            int x=a[j]+b[j];int abs=Math.Abs(x);
                            if(abs>28000)x=Math.Sign(x)*(28000+(int)(4767.0*Math.Tanh((abs-28000)/4767.0)));
                            mix[j]=(short)x;
                        }
                        for(int k=0;k<ids.Length;k++){
                            Buffer.BlockCopy(streams[k]==0?mix:streams[k]==1?a:b,0,bytes,0,n*4);
                            Write(writer,ids[k],bytes,n*4,t,(long)(at+n)*10000000/48000-t,false);
                        }
                        at+=n;
                    }
                }
                Check(Fn<Plain>(writer,11)(writer),"无法完成 MP4 文件");
            }finally{Release(writer);Release(attrs);}
            if(audioCount>1)SetAudioDefaults(path,audioCount);
        }
    }
}
