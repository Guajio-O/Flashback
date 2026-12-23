using System;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Flashback
{
    sealed class Recorder
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Memory {public uint Length,Load; public ulong Total,Available,Page,FreePage,Virtual,FreeVirtual,Extended;}
        [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx(ref Memory m);
        [DllImport("winmm.dll")]static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")]static extern int timeEndPeriod(int ms);
        public static long Limit(){
            Memory m=new Memory();m.Length=(uint)Marshal.SizeOf(m);
            if(!GlobalMemoryStatusEx(ref m))return 1024L<<20;
            return Math.Max(128L<<20,Math.Min((long)m.Total/4,(long)m.Available/2));
        }

        public volatile int SysVolume,MicVolume,Measured;
        public volatile string Backend="正在初始化…", AudioWarning="";
        public volatile bool Running,Ready,Stopping;
        public int W,H;
        public BufferStore Store;
        public Settings Config;
        public Action<string> Failed=delegate{};
        public Action Finished=delegate{};
        Thread background;
        Screen screen;
        const long Tick=BufferStore.Tick;

        public void Start(Settings s){
            Config=s.Copy();screen=s.Monitor;
            Config.Size(screen,out W,out H);
            long limit=Limit();
            if(s.EstimateMB*1048576>limit)
                throw new Exception(string.Format("预计需 {0:F0} MB 缓存，可用预算为 {1:F0} MB。请缩短时长或调低码率。",s.EstimateMB,limit/1048576.0));
            Store=new BufferStore(Config,W,H,limit);
            SysVolume=s.SystemVolume;MicVolume=s.MicVolume;
            Running=true;
            background=new Thread(Run){IsBackground=true,Name="Flashback Capture"};
            background.SetApartmentState(ApartmentState.MTA);
            background.Start();
        }
        public void Stop(){Stopping=true;}
        public void Wait(){if(background!=null) background.Join();}
        void Warn(string s){AudioWarning=s;}
        void Run(){
            bool period=timeBeginPeriod(1)==0;
            try{
                using(var desktop=new Desktop(screen,W,H,Config.Cursor))
                using(var encoder=new VideoEncoder(W,H,Config.Fps,Config.Rate,Config.KeySeconds,Config.Codec,Config.Accel,Store.Push))
                using(var speakers=Config.SystemOn?new AudioSource(false,Config.SystemId):null)
                using(var mic=Config.MicOn?new AudioSource(true,Config.MicId):null){
                    if(Stopping)return;
                    Backend=desktop.Backend+"  ·  "+encoder.Backend;
                    long origin=BufferStore.Now;
                    if(speakers!=null)speakers.Start((t,x)=>Store.Audio(0,t-origin,x,SysVolume),Warn);
                    if(mic!=null)mic.Start((t,x)=>Store.Audio(1,t-origin,x,MicVolume),Warn);
                    var pixels=new byte[W*H*3/2];
                    long next=origin,last=origin,step=Tick/Config.Fps;
                    int count=0;
                    while(!Stopping){
                        long now=BufferStore.Now;
                        if(now<next){
                            int delay=(int)((next-now)/10000);
                            if(delay>=2)Thread.Sleep(delay-1);else Thread.Sleep(1);
                            continue;
                        }
                        desktop.Grab(pixels);
                        encoder.Push(pixels,now-origin);
                        if(!Ready || count==0) Store.Header(encoder.SequenceHeader);
                        count++;
                        if(!Ready && Store.Seconds>=.25)Ready=true;
                        if(!Ready && now-origin>12*Tick)throw new Exception("未收到可用视频帧。请尝试 H.264 软件编码，并将分辨率设为 720p。");
                        if(now-last>=Tick){
                            Backend=desktop.Backend+"  ·  "+encoder.Backend;
                            Measured=(int)Math.Round(count*(double)Tick/(now-last));count=0;last=now;
                        }
                        next+=step;
                        if(next<=now)next=now+step;
                    }
                }
            }catch(Exception e){if(!Stopping)Failed(e.Message);}
            finally{
                if(period)timeEndPeriod(1);
                Running=false;Ready=false;Finished();
            }
        }
    }
    static class Files
    {
        public static string Save(Clip clip,DateTime when){
            Directory.CreateDirectory(clip.Set.Folder);
            string name=clip.Set.Prefix+"_"+when.ToString("yyyyMMdd_HHmmss_fff");
            string final=Path.Combine(clip.Set.Folder,name+".mp4");
            string temp=Path.Combine(clip.Set.Folder,".flashback-"+Guid.NewGuid().ToString("N")+".mp4");
            try{
                Mp4.Export(temp,clip);
                if(new FileInfo(temp).Length<128)throw new Exception("生成的 MP4 内容为空。请检查编码设置。");
                for(int i=1;File.Exists(final);i++)final=Path.Combine(clip.Set.Folder,name+"_"+i+".mp4");
                File.Move(temp,final);
                return final;
            }finally{try{if(File.Exists(temp))File.Delete(temp);}catch{}}
        }
    }
}
