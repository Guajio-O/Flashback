using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Shell;
using System.Reflection;
using System.Runtime.InteropServices;
using System.IO;
using Forms=System.Windows.Forms;
using Keys=System.Windows.Forms.Keys;
using Brush=System.Windows.Media.Brush;

[assembly:AssemblyTitle("闪回 · 即时重放")]
[assembly:AssemblyProduct("Flashback Replay")]
[assembly:AssemblyDescription("Windows 本地桌面回放工具")]
[assembly:AssemblyVersion("1.0.0.0")]
namespace Flashback {
    static class Program {
        [STAThread] static void Main(){
            bool first;
            using(var mutex=new Mutex(true,@"Local\FlashbackReplay.Desktop.1",out first)){
                if(!first){MessageBox.Show("闪回已在运行。双击任务栏右侧的闪回图标可打开主窗口。","闪回");return;}
                bool mf=false;
                try{
                    Mp4.Start();mf=true;
                    var app=new Application();
                    var view=new View(false);
                    app.Run(view.Window);
                }catch(Exception e){MessageBox.Show(e.GetBaseException().Message,"闪回启动失败",MessageBoxButton.OK,MessageBoxImage.Warning);}
                finally{if(mf)Mp4.Stop();}
            }
        }
    }

    sealed partial class View {
        [DllImport("user32.dll",SetLastError=true)]static extern bool RegisterHotKey(IntPtr h,int id,int mods,int key);
        [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr h,int id);
        IntPtr handle;
        public Window Window;
        readonly bool test;
        readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(230)};
        Settings cfg;
        Forms.NotifyIcon tray;
        Forms.ToolStripMenuItem trayToggle,traySave;
        System.Drawing.Icon icon;
        Recorder rec;
        bool exiting,saving,hotToggle,hotSave,hiddenNotice;
        string lastWarning="",keyWarning="";
        DateTime noticeEnd=DateTime.MinValue;
        long nextSave;
        int page;
        Task write;
        T At<T>(string n) where T:class {return Window.FindName(n) as T;}
        Button B(string n){return At<Button>(n);}
        TextBlock T(string n){return At<TextBlock>(n);}
        void Click(string name,Action call){B(name).Click+=(a,b)=>call();}
        static Brush Ink(string hex){var b=(SolidColorBrush)new BrushConverter().ConvertFromString(hex);b.Freeze();return b;}
        static TextBlock Label(string value,double size,string color,bool strong=false){
            return new TextBlock{Text=value,FontSize=size,Foreground=Ink(color),FontWeight=strong?FontWeights.DemiBold:FontWeights.Normal,
                VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        }
        static TextBlock Glyph(string glyph,double size,string color){
            var x=Label(glyph,size,color);x.FontFamily=new FontFamily("Segoe MDL2 Assets");return x;
        }
        static string Clock(double seconds){int s=(int)Math.Floor(seconds);return (s/60).ToString("00")+":"+(s%60).ToString("00");}
        void UI(Action a){if(!exiting&&!Window.Dispatcher.HasShutdownStarted)Window.Dispatcher.BeginInvoke(a);}
        static string Hotkey(int code){
            Keys k=(Keys)code;
            return ((k&Keys.Control)!=0?"Ctrl+":"")+((k&Keys.Shift)!=0?"Shift+":"")+((k&Keys.Alt)!=0?"Alt+":"")+(k&Keys.KeyCode).ToString();
        }
        bool Register(int id,int code){
            Keys k=(Keys)code;
            int mods=((k&Keys.Control)!=0?2:0)|((k&Keys.Shift)!=0?4:0)|((k&Keys.Alt)!=0?1:0)|0x4000;
            return RegisterHotKey(handle,id,mods,code&65535);
        }
        void Bind(){
            if(test||handle==IntPtr.Zero)return;
            UnregisterHotKey(handle,11);UnregisterHotKey(handle,12);
            hotToggle=Register(11,cfg.ToggleKey);
            int firstError=hotToggle?0:Marshal.GetLastWin32Error();
            hotSave=Register(12,cfg.SaveKey);
            int lastError=hotSave?0:Marshal.GetLastWin32Error();
            keyWarning="";
            if(!hotToggle||!hotSave){
                string unavailable=(!hotToggle?Hotkey(cfg.ToggleKey)+"  ":"")+(!hotSave?Hotkey(cfg.SaveKey):"");
                keyWarning=(firstError==1409||lastError==1409)?"快捷键已被占用  ·  "+unavailable+"  请在设置中更换":
                    "系统未允许全局快捷键  ·  "+unavailable+"  请在窗口内操作";
                Notice(keyWarning,true);
            }
        }
        IntPtr Messages(IntPtr h,int m,IntPtr w,IntPtr l,ref bool handled){
            if(m==0x312&&!exiting){
                handled=true;
                if(listening!=null){ReadKey(w.ToInt32()==11?cfg.ToggleKey:cfg.SaveKey);return IntPtr.Zero;}
                if(w.ToInt32()==11)Toggle();else if(w.ToInt32()==12)Save();
            }
            return IntPtr.Zero;
        }
        public View(bool testing){
            test=testing;
            cfg=test?new Settings():Settings.Load();
            Assembly asm=Assembly.GetExecutingAssembly();
            using(var stream=asm.GetManifestResourceStream("Main.xaml"))Window=(Window)XamlReader.Load(stream);
            using(var stream=asm.GetManifestResourceStream("Flashback.ico")){
                icon=new System.Drawing.Icon(stream,256,256);
                var src=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();At<Image>("Brand").Source=src;Window.Icon=src;
            }
            if(!test){
                var area=SystemParameters.WorkArea;
                Window.Width=Math.Min(Window.Width,area.Width-16);Window.Height=Math.Min(Window.Height,area.Height-16);
                WindowChrome.SetWindowChrome(Window,new WindowChrome{CaptionHeight=0,CornerRadius=new CornerRadius(0),GlassFrameThickness=new Thickness(0),ResizeBorderThickness=new Thickness(6),UseAeroCaptionButtons=false});
            }
            At<Grid>("TitleArea").MouseLeftButtonDown+=(a,e)=>{
                if(e.OriginalSource==a || e.OriginalSource is TextBlock || e.OriginalSource is Image){
                    if(e.ClickCount==2)Maximize();else Window.DragMove();
                }
            };
            Click("MinButton",()=>Window.WindowState=WindowState.Minimized);
            Click("MaxButton",Maximize);Click("CloseButton",Window.Close);
            Click("TrayButton",Hide);Click("HomeTab",()=>Navigate(0));Click("LibraryTab",()=>Navigate(1));
            Click("OptionsTab",()=>Navigate(2));Click("SeeAll",()=>Navigate(1));
            Click("Toggle",Toggle);Click("Save",Save);
            Click("Refresh",Reload);Click("ShowFolder",OpenFolder);
            Click("Apply",Apply);Click("Cancel",()=>Navigate(0));
            Window.PreviewKeyDown+=KeyDown;
            Window.StateChanged+=(a,b)=>B("MaxButton").Content=Window.WindowState==WindowState.Maximized?"\uE923":"\uE922";
            Window.SourceInitialized+=(a,b)=>{
                if(test)return;
                handle=new WindowInteropHelper(Window).Handle;HwndSource.FromHwnd(handle).AddHook(Messages);
                PrepareTray();Bind();Update();
            };
            Window.Loaded+=(a,b)=>{if(!test){timer.Start();if(cfg.StartCapture)Toggle();}};
            Window.Closing+=(a,e)=>{
                if(exiting||test)return;
                if(cfg.Tray){e.Cancel=true;Hide();return;}
                e.Cancel=true;UI(Exit);
            };
            Window.Closed+=(a,b)=>{
                timer.Stop();
                if(tray!=null){tray.Visible=false;tray.Dispose();tray=null;}
                if(handle!=IntPtr.Zero){UnregisterHotKey(handle,11);UnregisterHotKey(handle,12);}
                icon.Dispose();
            };
            At<Canvas>("Wave").SizeChanged+=(a,b)=>DrawWave();
            timer.Tick+=(a,b)=>Update();
            Navigate(0);
        }
        void Maximize(){
            if(Window.WindowState==WindowState.Maximized)Window.WindowState=WindowState.Normal;
            else{Window.MaxHeight=SystemParameters.WorkArea.Height;Window.WindowState=WindowState.Maximized;}
        }
        void PrepareTray(){
            tray=new Forms.NotifyIcon{Icon=icon,Text="闪回 · 尚未缓存",Visible=true};
            var menu=new Forms.ContextMenuStrip();
            menu.Items.Add("打开闪回",null,(a,b)=>Restore());menu.Items.Add(new Forms.ToolStripSeparator());
            trayToggle=new Forms.ToolStripMenuItem("开始缓存",null,(a,b)=>Toggle());
            traySave=new Forms.ToolStripMenuItem("保存回放",null,(a,b)=>Save());
            menu.Items.Add(trayToggle);menu.Items.Add(traySave);
            menu.Items.Add("打开保存目录",null,(a,b)=>OpenFolder());menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出闪回",null,(a,b)=>Exit());
            tray.ContextMenuStrip=menu;tray.DoubleClick+=(a,b)=>Restore();
            tray.BalloonTipClicked+=(a,b)=>Restore();
        }
        void Restore(){Window.Show();if(Window.WindowState==WindowState.Minimized)Window.WindowState=WindowState.Normal;Window.Activate();}
        void Hide(){
            if(tray==null)return;
            Window.Hide();
            if(!hiddenNotice){
                tray.ShowBalloonTip(2200,"闪回已隐藏到托盘",rec==null?"双击托盘图标打开窗口，右键选择退出。":"缓存仍在运行。按 "+Hotkey(cfg.ToggleKey)+" 停止缓存。",Forms.ToolTipIcon.Info);
                hiddenNotice=true;
            }
        }
        void Exit(){
            if(exiting)return;
            exiting=true;timer.Stop();
            if(rec!=null){rec.Stop();rec.Wait();rec=null;}
            if(write!=null&&!write.IsCompleted)write.Wait();
            Window.Close();
        }
        void Notice(string text,bool alert=false,int seconds=6){
            noticeEnd=DateTime.Now.AddSeconds(seconds);
            T("Footer").Text=text;T("Footer").ToolTip=text;
            T("Footer").Foreground=Ink(alert?"#AC4F2D":"#117368");
            if(tray!=null&&((alert&&!Window.IsVisible)||cfg.Notify&&(!Window.IsVisible||Window.WindowState==WindowState.Minimized)))
                tray.ShowBalloonTip(2400,"闪回",text,alert?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);
        }
        void Toggle(){
            if(test||exiting)return;
            if(rec!=null){if(!rec.Stopping){rec.Stop();Update();}return;}
            try{
                lastWarning="";noticeEnd=DateTime.MinValue;
                var active=new Recorder();
                active.Failed=s=>UI(()=>{Notice(s,true,20);if(Window.IsVisible)MessageBox.Show(Window,s,"无法继续缓存",MessageBoxButton.OK,MessageBoxImage.Warning);});
                active.Finished=()=>UI(()=>{if(rec==active){rec=null;if(page==2)Budget();Update();}});
                rec=active;active.Start(cfg);
                ResetAuto();if(page==2)Budget();
            }catch(Exception e){rec=null;Notice(e.Message,true,15);if(Window.IsVisible)MessageBox.Show(Window,e.Message,"无法开始缓存");}
            Update();
        }
        void ResetAuto(){nextSave=cfg.AutoSeconds==0?long.MaxValue:BufferStore.Now+cfg.AutoSeconds*BufferStore.Tick;}
        void Save(){
            if(saving){Notice("正在写入上一个片段，请稍候。");return;}
            if(rec==null||rec.Stopping){Notice("请先开始缓存，再保存回放。",true);return;}
            Clip c=rec.Store.Snapshot();
            if(c==null){Notice("正在等待第一组视频帧，请稍后保存。");return;}
            c.Set.Folder=cfg.Folder;c.Set.Prefix=cfg.Prefix;c.Set.Mode=cfg.Mode;c.Set.AudioRate=cfg.AudioRate;
            saving=true;DateTime when=DateTime.Now;
            write=Task.Run(()=>{
                try{
                    string fn=Files.Save(c,when);
                    UI(()=>{
                        saving=false;Reload();Update();
                        Notice("已保存 "+Clock(c.Duration/10000000.0)+"  ·  "+Path.GetFileName(fn),false,10);
                        if(cfg.Beep)System.Media.SystemSounds.Asterisk.Play();
                    });
                }catch(Exception ex){UI(()=>{saving=false;Notice("保存失败  ·  "+ex.Message,true,20);Update();});}
            });
            Update();
        }
        void Update(){
            bool on=rec!=null,stopping=on&&rec.Stopping,ready=on&&rec.Ready&&!stopping;
            double sec=on?rec.Store.Seconds:0;
            if(ready&&!saving&&BufferStore.Now>=nextSave){ResetAuto();Save();return;}
            int limit=on?rec.Config.Seconds:cfg.Seconds;
            var mint=Ink("#71F3D1");
            At<System.Windows.Shapes.Ellipse>("RunningDot").Fill=on?mint:Ink("#A4B6D1");
            T("State").Text=stopping?"正在停止":ready?"正在缓存":on?"正在启动":"等待开始";
            T("Elapsed").Text=Clock(Math.Min(limit,sec));T("Target").Text="/ "+Clock(limit);
            T("LiveInfo").Text=on?string.Format("{0} FPS   ·   {1:F1} MB",rec.Measured,rec.Store.Bytes/1048576.0):"";
            T("Guide").Text=ready?"随时保存最近 "+limit+" 秒，保存后继续缓存":on?"正在准备屏幕与声音…":"开始缓存后，随时保存刚刚发生的画面";
            T("ToggleLabel").Text=on?"停止缓存":"开始缓存"; T("ToggleIcon").Text=on?"\uE71A":"\uE768";
            B("Toggle").Background=on?Ink("#FFC2AE"):mint;
            B("Toggle").IsEnabled=!stopping;B("Save").IsEnabled=ready&&!saving;
            T("SaveLabel").Text=saving?"正在保存":"保存回放";
            T("ToggleHint").Text=Hotkey(cfg.ToggleKey);T("SaveHint").Text=Hotkey(cfg.SaveKey);
            T("ToggleHint").Visibility=T("ToggleHint").Text.Length>8?Visibility.Collapsed:Visibility.Visible;
            T("SaveHint").Visibility=T("SaveHint").Text.Length>8?Visibility.Collapsed:Visibility.Visible;
            B("Toggle").ToolTip=Hotkey(cfg.ToggleKey);B("Save").ToolTip=Hotkey(cfg.SaveKey);
            if(on&&rec.AudioWarning!=""&&rec.AudioWarning!=lastWarning){lastWarning=rec.AudioWarning;Notice(lastWarning,true,15);}
            bool conflict=!test&&handle!=IntPtr.Zero&&(!hotToggle||!hotSave);
            if(DateTime.Now>=noticeEnd){
                var footer=T("Footer");
                footer.Text=on&&lastWarning!=""?lastWarning:conflict?keyWarning:
                    on?rec.Backend:"保存到   "+cfg.Folder;
                footer.ToolTip=footer.Text;footer.Foreground=Ink(conflict||on&&lastWarning!=""?"#AC4F2D":"#66768D");
            }
            T("FooterRight").Text=on?string.Format("{0} × {1}   ·   {2}",rec.W,rec.H,rec.Config.Codec):"仅本机保存   ·   MP4";
            if(tray!=null){
                trayToggle.Text=(on?"停止缓存    ":"开始缓存    ")+Hotkey(cfg.ToggleKey);trayToggle.Enabled=!stopping;
                traySave.Text="保存回放    "+Hotkey(cfg.SaveKey);traySave.Enabled=ready&&!saving;
                var tip=on?"闪回 · 正在缓存 "+Clock(Math.Min(limit,sec)):"闪回 · 尚未缓存";
                if(tray.Text!=tip)tray.Text=tip;
            }
            Meter(sec/limit,on);
        }
    }
}
