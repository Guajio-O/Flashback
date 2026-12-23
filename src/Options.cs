using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Keys=System.Windows.Forms.Keys;

namespace Flashback {
    sealed partial class View {
        TextBox seconds,rate,interval,prefix,folder;
        ComboBox screen,height,fps,keySeconds,codec,accel,sys,mic,mode,aRate;
        CheckBox cursor,sysOn,micOn,trayOn,startOn,beepOn,balloon;
        Slider sysGain,micGain;
        Button toggleKey,saveKey,listening;
        readonly List<StackPanel> sections=new List<StackPanel>();
        readonly List<FrameworkElement> fixedWhenOn=new List<FrameworkElement>();
        StackPanel current;
        static string[] codecs={"H264","HEVC","AV1"};
        static string[] codecLabels={"H.264 / AVC（推荐）","H.265 / HEVC","AV1"};
        static int[] heights={0,720,1080,1440,2160},rates={15,24,30,60,90,120},audios={128,160,192};
        static string[] quality={"原生分辨率","最高 720p","最高 1080p","最高 1440p","最高 2160p"};
        readonly List<string> accels=new List<string>();
        string[] screens,outputs,inputs;
        void Section(string name){
            current=new StackPanel();sections.Add(current);
            var title=Label(name,17,"#152A40",true);title.Margin=new Thickness(0,0,0,7);current.Children.Add(title);
            At<StackPanel>("Fields").Children.Add(Card(current,new Thickness(21,17,21,18),new Thickness(0,0,0,13)));
        }
        void Row(params object[] pairs){
            Grid g=new Grid{Margin=new Thickness(-6,7,-6,4)};
            for(int i=0;i<pairs.Length;i+=2){
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var stack=new StackPanel{Margin=new Thickness(6,0,6,0)};
                string title=(string)pairs[i];
                if(title!=""){var l=Label(title,13,"#566983");l.Margin=new Thickness(0,0,0,6);stack.Children.Add(l);}
                var e=(FrameworkElement)pairs[i+1];
                stack.Children.Add(e);Grid.SetColumn(stack,i/2);g.Children.Add(stack);
            }
            current.Children.Add(g);
        }
        static TextBox Box(object text){return new TextBox{Text=text.ToString()};}
        static ComboBox List(IEnumerable<string> items,int selected){
            var c=new ComboBox{ItemsSource=items.ToArray()};c.SelectedIndex=Math.Max(0,selected);return c;
        }
        static CheckBox Switch(string title,bool flag){return new CheckBox{Content=title,IsChecked=flag,Height=36};}
        static int Number(TextBox b,string name){int n;if(!int.TryParse(b.Text.Trim(),out n))throw new Exception(name+"需要输入整数。");return n;}
        Grid Gain(bool microphone,int value){
            var g=new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(52)});
            var l=Label(value+"%",13,"#17766F",true);l.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(l,1);
            Slider slider=new Slider{Minimum=0,Maximum=200,TickFrequency=1,IsSnapToTickEnabled=true,Value=value,VerticalAlignment=VerticalAlignment.Center,Height=28};
            slider.ValueChanged+=(a,e)=>{l.Text=(int)slider.Value+"%";
                if(rec!=null){if(microphone)rec.MicVolume=(int)slider.Value;else rec.SysVolume=(int)slider.Value;}};
            if(microphone)micGain=slider;else sysGain=slider;
            g.Children.Add(slider);g.Children.Add(l);return g;
        }
        ComboBox Device(bool isMic,string id,out string[] ids){
            var map=AudioSource.Devices(isMic);
            var keys=new List<string>{""};var labels=new List<string>{"跟随系统默认设备"};
            foreach(var kv in map){keys.Add(kv.Key);labels.Add(kv.Value);}
            if(!keys.Contains(id)){keys.Add(id);labels.Add("原设备未连接，请重新选择");}
            ids=keys.ToArray();
            return List(labels,keys.IndexOf(id));
        }
        Button KeyButton(int key){
            var b=new Button{Content=Hotkey(key),Tag=key,Height=36,Padding=new Thickness(8,3,8,3)};
            b.Click+=(s,e)=>{CancelKey();listening=b;b.Content="请按新的快捷键，Esc 取消";b.Focus();};
            b.LostKeyboardFocus+=(s,e)=>{if(listening==b)CancelKey();};return b;
        }
        void CancelKey(){if(listening!=null){listening.Content=Hotkey((int)listening.Tag);listening=null;}}
        void ReadKey(int key){if(listening!=null){listening.Tag=key;CancelKey();}}
        void KeyDown(object sender,KeyEventArgs e){
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(listening!=null && key==Key.Escape){e.Handled=true;CancelKey();return;}
            if(key==Key.LeftAlt||key==Key.RightAlt||key==Key.LeftCtrl||key==Key.RightCtrl||key==Key.LeftShift||key==Key.RightShift)return;
            var k=(Keys)KeyInterop.VirtualKeyFromKey(key);
            if((Keyboard.Modifiers&ModifierKeys.Alt)!=0)k|=Keys.Alt;
            if((Keyboard.Modifiers&ModifierKeys.Control)!=0)k|=Keys.Control;
            if((Keyboard.Modifiers&ModifierKeys.Shift)!=0)k|=Keys.Shift;
            if(listening==null){
                // 当系统不允许全局注册时，仍可在闪回窗口内使用这些快捷键。
                if(!hotToggle && (int)k==cfg.ToggleKey){e.Handled=true;if(!e.IsRepeat)Toggle();}
                else if(!hotSave && (int)k==cfg.SaveKey){e.Handled=true;if(!e.IsRepeat)Save();}
                return;
            }
            e.Handled=true;
            if((Keyboard.Modifiers&ModifierKeys.Windows)!=0){Notice("请使用 Ctrl、Alt 或 Shift 组合键。",true);return;}
            if((k&Keys.Modifiers)==0 && (key<Key.F1||key>Key.F24)){Notice("请使用组合键或 F1 至 F24。",true);return;}
            ReadKey((int)k);
        }
        void SetAccel(string selected){
            accels.Clear();accels.AddRange(new[]{"Auto","Hardware","Software"});
            var labels=new List<string>{"自动（优先硬件）","仅硬件编码","仅软件编码"};
            if(codec.SelectedIndex>=0){
                try{foreach(string n in VideoEncoder.HardwareNames(codecs[codec.SelectedIndex])){
                    accels.Add("GPU:"+n);labels.Add(n);
                }}catch{}
            }
            accel.ItemsSource=labels;accel.SelectedIndex=Math.Max(0,accels.IndexOf(selected));
        }
        void Edit(int section){
            CancelKey();
            At<StackPanel>("Fields").Children.Clear();sections.Clear();fixedWhenOn.Clear();
            Section("画面与缓存");
            var displays=Forms.Screen.AllScreens;
            screens=displays.Select(x=>x.DeviceName).ToArray();
            screen=List(displays.Select((x,i)=>"屏幕 "+(i+1)+(x.Primary?"（主屏）":"")+"   "+x.Bounds.Width+" × "+x.Bounds.Height),Array.IndexOf(screens,cfg.Monitor.DeviceName));
            Row("录制屏幕",screen,"回放时长（5 – 600 秒）",seconds=Box(cfg.Seconds),"画面尺寸",height=List(quality,Array.IndexOf(heights,cfg.Height)));
            Row("目标帧率",fps=List(rates.Select(r=>r+" FPS"),Array.IndexOf(rates,cfg.Fps)),"视频码率（2 – 100 Mbps）",rate=Box(cfg.Rate),"关键帧间隔",keySeconds=List(Enumerable.Range(1,5).Select(i=>i+" 秒"),cfg.KeySeconds-1));
            Row("视频编码",codec=List(codecLabels,Array.IndexOf(codecs,cfg.Codec)),"编码器",accel=new ComboBox(),"鼠标指针",cursor=Switch("录入鼠标指针",cfg.Cursor));
            SetAccel(cfg.Accel);codec.SelectionChanged+=(a,b)=>SetAccel("Auto");
            Section("声音与音轨");
            Row("系统声音",sysOn=Switch("录制系统声音",cfg.SystemOn),"播放设备",sys=Device(false,cfg.SystemId,out outputs),"系统音量",Gain(false,cfg.SystemVolume));
            Row("麦克风",micOn=Switch("录制麦克风",cfg.MicOn),"输入设备",mic=Device(true,cfg.MicId,out inputs),"麦克风音量",Gain(true,cfg.MicVolume));
            Row("双路同时录制时",mode=List(new[]{"混音 + 两路独立音轨","仅混音","仅两路独立音轨"},cfg.Mode),"每轨 AAC 码率",aRate=List(audios.Select(r=>r+" kbps"),Array.IndexOf(audios,cfg.AudioRate)));
            Section("文件与快捷键");
            var path=new DockPanel();
            var browse=new Button{Content="选择目录",Height=36,Padding=new Thickness(14,0,14,0),Margin=new Thickness(10,0,0,0)};
            DockPanel.SetDock(browse,Dock.Right);path.Children.Add(browse);path.Children.Add(folder=Box(cfg.Folder));
            browse.Click+=(a,b)=>{
                using(var d=new Forms.FolderBrowserDialog{Description="选择 MP4 保存目录",SelectedPath=folder.Text,ShowNewFolderButton=true}){
                    if(d.ShowDialog()==Forms.DialogResult.OK) folder.Text=d.SelectedPath;
                }
            };
            Row("MP4 保存目录",path);
            Row("文件名前缀",prefix=Box(cfg.Prefix),"定时保存间隔（秒，0 为关闭）",interval=Box(cfg.AutoSeconds));
            Row("开始 / 停止缓存",toggleKey=KeyButton(cfg.ToggleKey),"保存回放",saveKey=KeyButton(cfg.SaveKey));
            Section("应用行为");
            Row("",trayOn=Switch("关闭窗口时隐藏到托盘",cfg.Tray),"",startOn=Switch("打开软件时自动开始缓存",cfg.StartCapture));
            Row("",beepOn=Switch("保存成功时播放提示音",cfg.Beep),"",balloon=Switch("在后台时显示保存通知",cfg.Notify));
            fixedWhenOn.AddRange(new FrameworkElement[]{sections[0],sysOn,sys,micOn,mic});
            seconds.TextChanged+=(a,b)=>Budget();rate.TextChanged+=(a,b)=>Budget();
            keySeconds.SelectionChanged+=(a,b)=>Budget();
            sysOn.Click+=(a,b)=>Budget();micOn.Click+=(a,b)=>Budget();
            Budget();
            var scroll=At<ScrollViewer>("Scroll");
            scroll.ScrollToTop();
            if(section>0)Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if(page==2)scroll.ScrollToVerticalOffset(sections[section].TranslatePoint(new Point(),At<StackPanel>("Fields")).Y-18);
            }));
        }
        void Budget(){
            bool active=rec!=null;
            foreach(var x in fixedWhenOn){x.IsEnabled=!active;x.Opacity=active?.57:1;}
            if(active){T("Estimate").Text="停止缓存后可修改画面和录音设备。音量调整即时生效。";return;}
            try{
                Settings s=cfg.Copy();s.Seconds=Number(seconds,"时长");s.Rate=Number(rate,"码率");s.KeySeconds=keySeconds.SelectedIndex+1;
                s.SystemOn=sysOn.IsChecked==true;s.MicOn=micOn.IsChecked==true;
                T("Estimate").Text=string.Format("预计缓存约 {0:N0} MB   ·   仅在保存片段时写入硬盘",s.EstimateMB);
            }catch{T("Estimate").Text="检查回放时长和码率后保存。";}
        }
        void Apply(){
            if(test)return;
            try{
                var s=cfg.Copy();
                if(rec==null){
                    s.ScreenId=screens[screen.SelectedIndex];s.Seconds=Number(seconds,"回放时长");s.Height=heights[height.SelectedIndex];
                    s.Fps=rates[fps.SelectedIndex];s.Rate=Number(rate,"视频码率");s.KeySeconds=keySeconds.SelectedIndex+1;
                    s.Codec=codecs[codec.SelectedIndex];s.Accel=accels[accel.SelectedIndex];s.Cursor=cursor.IsChecked==true;
                    s.SystemOn=sysOn.IsChecked==true;s.SystemId=outputs[sys.SelectedIndex];
                    s.MicOn=micOn.IsChecked==true;s.MicId=inputs[mic.SelectedIndex];
                }
                s.Mode=mode.SelectedIndex;s.AudioRate=audios[aRate.SelectedIndex];s.SystemVolume=(int)sysGain.Value;s.MicVolume=(int)micGain.Value;
                s.Folder=folder.Text.Trim();s.Prefix=prefix.Text.Trim();s.AutoSeconds=Number(interval,"定时保存间隔");
                s.SaveKey=(int)saveKey.Tag;s.ToggleKey=(int)toggleKey.Tag;
                s.Tray=trayOn.IsChecked==true;s.Beep=beepOn.IsChecked==true;s.StartCapture=startOn.IsChecked==true;s.Notify=balloon.IsChecked==true;
                s.Validate();DirectoryHelper(s.Folder);s.Save();cfg=s;ResetAuto();Navigate(0);
                Notice("设置已保存");Bind();
            }catch(Exception e){MessageBox.Show(Window,e.Message,"请检查设置",MessageBoxButton.OK,MessageBoxImage.Warning);}
        }
        static void DirectoryHelper(string path){System.IO.Directory.CreateDirectory(path);}
    }
}
