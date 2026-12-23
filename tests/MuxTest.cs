using System;
using System.IO;
namespace Flashback {
    class MuxTest {
        static void Main(){
            Mp4.Start();
            try{
                Settings s=new Settings{MicOn=true,Seconds=5,Fps=30,Rate=3};
                int w=640,h=360;
                var store=new BufferStore(s,w,h,1024*1024*200);
#if LIVE
                using(var enc=new VideoEncoder(w,h,s.Fps,s.Rate,1,s.Codec,s.Accel,store.Push)){
                    Console.WriteLine(enc.Backend);
                    byte[] nv=new byte[w*h*3/2];
                    for(int i=w*h;i<nv.Length;i++)nv[i]=128;
                    for(int i=0;i<247;i++){
                        for(int j=0;j<h;j++)for(int k=0;k<w;k++)nv[j*w+k]=(byte)(16+((i*6+j+k)%220));
                        enc.Push(nv,i*10000000L/30);
                    }
                    enc.Drain();
                    store.Header(enc.SequenceHeader);
                }
#else
                store.Header(new byte[]{0,0,0,1,103,66,0,30,149,168,40,11,254,92,5,5,5,2,0,0,0,1,104,206,60,128});
                for(int i=0;i<247;i++)
                    store.Push(i*10000000L/30,333333,i%30==0,new byte[]{0,0,0,1,(byte)(i%30==0?101:65),136,128,255,255});
#endif
                for(int i=0;i<830;i++){
                    for(int k=0;k<2;k++){
                        var pcm=new float[960];
                        for(int j=0;j<480;j++)pcm[j*2]=pcm[j*2+1]=(float)(.3*Math.Sin((i*480+j)*2*Math.PI*(k==0?440:660)/48000));
                        store.Audio(k,i*100000L,pcm,100);
                    }
                }
                var clip=store.Snapshot();
                if(clip==null||!clip.Video[0].Key||clip.Duration<50000000||clip.Duration>71000000)throw new Exception("Bad GOP retention");
                Console.WriteLine("Frames {0} Duration {1} Size {2} Header {3} First {4}",clip.Video.Length,clip.Duration,store.Bytes,clip.Header==null?0:clip.Header.Length,clip.Video[0].T);
                for(int i=0;i<5;i++){
                    clip.Set.Mode=i%3;clip.Set.MicOn=i<3;clip.Set.SystemOn=i<4;
                    var path="test"+i+".mp4";
                    Mp4.Export(path,clip);
                    Console.WriteLine(path+" "+new FileInfo(path).Length);
                }
            }catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
            finally{Mp4.Stop();}
        }
    }
}
