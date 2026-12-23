using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using System.Windows.Forms;

namespace Flashback
{
    public sealed class Settings
    {
        public int Seconds=30, Fps=60, KeySeconds=2, Height=1080, Rate=15, AudioRate=192, AutoSeconds=0;
        public int SystemVolume=100, MicVolume=100, Mode=0;
        public string Codec="H264", Accel="Auto", ScreenId="", SystemId="", MicId="";
        public bool SystemOn=true, MicOn=false, Cursor=true, Tray=true, Beep=true, StartCapture=false, Notify=true;
        public string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"Flashback");
        public string Prefix="闪回";
        public int ToggleKey=(int)(Keys.Alt|Keys.F9), SaveKey=(int)(Keys.Alt|Keys.F10);
        public static string Dir { get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FlashbackReplay");} }
        public Settings Copy(){return (Settings)MemberwiseClone();}
        public Screen Monitor {
            get{return Screen.AllScreens.FirstOrDefault(x=>x.DeviceName==ScreenId)??Screen.PrimaryScreen;}
        }
        public void Size(Screen monitor,out int w,out int h){
            int sw=monitor.Bounds.Width,sh=monitor.Bounds.Height;
            double ratio=Height==0?1:Math.Min(1.0,Math.Min(Height/(double)sh,(Height*16.0/9)/sw));
            w=(int)Math.Round(sw*ratio/2)*2;
            h=(int)Math.Round(sh*ratio/2)*2;
        }
        public double EstimateMB {get{return (Seconds+KeySeconds)*(Rate*125000.0+192000*((SystemOn?1:0)+(MicOn?1:0)))/1048576;}}
        public void Validate(){
            if(Seconds<5||Seconds>600)throw new Exception("回放时长请填写 5 到 600 秒。");
            if(!new[]{15,24,30,60,90,120}.Contains(Fps)||!new[]{0,720,1080,1440,2160}.Contains(Height))throw new Exception("请重新选择帧率和分辨率。");
            if(KeySeconds<1||KeySeconds>5||Rate<2||Rate>100||!new[]{128,160,192}.Contains(AudioRate))throw new Exception("请检查关键帧间隔和码率。");
            if(Mode<0||Mode>2||MicVolume<0||MicVolume>200||SystemVolume<0||SystemVolume>200)throw new Exception("请检查音频选项。");
            if(!new[]{"H264","HEVC","AV1"}.Contains(Codec)||(!new[]{"Auto","Software","Hardware"}.Contains(Accel)&&!Accel.StartsWith("GPU:")))throw new Exception("请重新选择编码器。");
            if(AutoSeconds<0||AutoSeconds>86400)throw new Exception("定时保存间隔可设为 0 到 86400 秒。");
            if(string.IsNullOrWhiteSpace(Folder)||!Path.IsPathRooted(Folder))throw new Exception("请选择完整的本地保存路径。");
            Folder=Path.GetFullPath(Folder);
            if(string.IsNullOrWhiteSpace(Prefix)||Prefix.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Prefix.Length>48)throw new Exception("文件名前缀无效，请输入 1 到 48 个合法字符。");
            if(ToggleKey==SaveKey||ToggleKey==0||SaveKey==0)throw new Exception("两组快捷键必须不同且不能为空。");
        }
        static string Config {get{return Path.Combine(Dir,"settings.xml");}}
        public static Settings Load(){
            if(!File.Exists(Config))return new Settings();
            try{
                using(var rd=XmlReader.Create(Config,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=131072})){
                    var s=(Settings)new XmlSerializer(typeof(Settings)).Deserialize(rd);
                    s.Validate();return s;
                }
            }catch{return new Settings();}
        }
        public void Save(){
            Validate();Directory.CreateDirectory(Dir);
            string tmp=Config+".new";
            using(var fs=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None))
                new XmlSerializer(typeof(Settings)).Serialize(fs,this);
            if(File.Exists(Config))File.Replace(tmp,Config,null);else File.Move(tmp,Config);
        }
    }
    sealed class Frame {public long T,D;public bool Key;public byte[] Data;}
    sealed class Sound {public long T;public short[] Pcm;}
    sealed class Clip {
        public Settings Set; public Frame[] Video;public Sound[] SystemTrack,MicTrack;
        public byte[] Header;public int W,H;
        public long Duration {get{Frame f=Video[Video.Length-1];return f.T+f.D-Video[0].T;}}
    }
    sealed class BufferStore {
        public const long Tick=10000000;
        public static long Now {get{long t=Stopwatch.GetTimestamp(),f=Stopwatch.Frequency;return (t/f)*Tick+(t%f)*Tick/f;}}
        readonly object gate=new object();
        readonly Queue<Frame> video=new Queue<Frame>();
        readonly Queue<long> keys=new Queue<long>();
        readonly Queue<Sound>[] sound={new Queue<Sound>(),new Queue<Sound>()};
        readonly Settings settings;
        readonly int width,height;
        readonly long cap;
        long bytes,tail,lastTime=-1,lastKey;
        byte[] header;
        public BufferStore(Settings s,int w,int h,long maxBytes){
            settings=s;width=w;height=h;cap=maxBytes;
        }
        public long Bytes {get{lock(gate)return bytes;}}
        public double Seconds {get{lock(gate)return video.Count==0?0:(tail-video.Peek().T)/(double)Tick;}}
        public void Header(byte[] data){if(data!=null&&data.Length>0)lock(gate)header=data;}
        // 按关键帧整组清理，保证任何时刻取出的第一帧都可以独立解码。
        public void Push(long t,long d,bool key,byte[] data){
            if(data==null||data.Length==0)return;
            lock(gate){
                if(!key && video.Count==0)return;
                if(t<=lastTime)t=lastTime+1;
                lastTime=t;tail=t+Math.Max(1,d);
                if(key){keys.Enqueue(t);lastKey=t;}
                video.Enqueue(new Frame{T=t,D=Math.Max(1,d),Key=key,Data=data});
                bytes+=data.Length;
                long target=tail-settings.Seconds*Tick;
                while(keys.Count>1 && (keys.ElementAt(1)<=target||bytes>cap)){
                    keys.Dequeue();
                    while(video.Peek().T<keys.Peek())bytes-=video.Dequeue().Data.Length;
                }
                if(tail-lastKey>(settings.KeySeconds+15)*Tick || bytes>cap*1.3)
                    throw new Exception("编码器未及时返回关键帧或缓存过大。请调低码率或切换为 H.264 软件编码。");
                TrimAudio(video.Peek().T);
            }
        }
        void TrimAudio(long cutoff){
            foreach(var q in sound)while(q.Count>0 && q.Peek().T+q.Peek().Pcm.Length*Tick/96000<=cutoff)
                bytes-=q.Dequeue().Pcm.Length*2;
        }
        public void Audio(int track,long t,float[] samples,int gain){
            short[] pcm=new short[samples.Length];
            float mult=32767f*gain/100;
            for(int i=0;i<pcm.Length;i++) pcm[i]=(short)Math.Min(32767,Math.Max(-32768,samples[i]*mult));
            lock(gate){
                sound[track].Enqueue(new Sound{T=t,Pcm=pcm});bytes+=pcm.Length*2;
                TrimAudio(t-(settings.Seconds+settings.KeySeconds+5)*Tick);
            }
        }
        public Clip Snapshot(){
            lock(gate){
                if(video.Count<2||tail-video.Peek().T<Tick/4)return null;
                return new Clip{Set=settings.Copy(),Video=video.ToArray(),Header=header,
                    SystemTrack=sound[0].ToArray(),MicTrack=sound[1].ToArray(),W=width,H=height};
            }
        }
    }
}
