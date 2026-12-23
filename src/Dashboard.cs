using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Diagnostics;
using System.Windows.Input;
using Path=System.IO.Path;
using Point=System.Windows.Point;

namespace Flashback {
    sealed partial class View {
        static Border Card(UIElement child,Thickness pad,Thickness margin){
            return new Border{Background=Brushes.White,BorderBrush=Ink("#E1E7F0"),BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(13),Padding=pad,Margin=margin,Child=child};
        }
        void Navigate(int target,int section=0){
            if(page==2){
                CancelKey();
                if(rec!=null){rec.SysVolume=cfg.SystemVolume;rec.MicVolume=cfg.MicVolume;}
            }
            page=target;
            string[] views={"Home","Library","Options"};
            for(int i=0;i<views.Length;i++){
                var button=B(views[i]+"Tab");
                button.Background=Ink(i==page?"#E0F6F0":"#00FFFFFF");
                button.Foreground=Ink(i==page?"#106B63":"#53647B");
                button.FontWeight=i==page?FontWeights.Bold:FontWeights.Normal;
                At<FrameworkElement>(views[i]).Visibility=i==page?Visibility.Visible:Visibility.Collapsed;
            }
            if(page==2)Edit(section);
            else{if(page==0){Summarize();DrawWave();}Reload();}
            Update();
        }
        void Tile(string glyph,string title,string subtitle,int section,string tip){
            var panel=new StackPanel{HorizontalAlignment=HorizontalAlignment.Stretch};
            var top=new StackPanel{Orientation=Orientation.Horizontal};
            top.Children.Add(Glyph(glyph,15,"#187E79"));
            var t=Label(title,13,"#62748B");t.Margin=new Thickness(8,0,0,0);top.Children.Add(t);
            var s=Label(subtitle,15,"#22334C",true);s.Margin=new Thickness(0,8,0,0);
            panel.Children.Add(top);panel.Children.Add(s);
            var b=new Button{Content=panel,ToolTip=tip,Padding=new Thickness(16,13,12,14),Margin=new Thickness(5,0,5,0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            b.Click+=(a,e)=>Navigate(2,section);
            At<Panel>("Summary").Children.Add(b);
        }
        void Summarize(){
            At<Panel>("Summary").Children.Clear();
            var scr=cfg.Monitor;
            int w,h;cfg.Size(scr,out w,out h);
            Tile("\uE7F4","回放时长",cfg.Seconds+" 秒",0,"修改缓存时长");
            Tile("\uE7F8","录制画面",(cfg.Height==0?"原画":h+"p")+"  ·  "+cfg.Fps+" FPS",0,scr.DeviceName+"   "+w+" × "+h);
            Tile("\uE767","录制声音",cfg.SystemOn?(cfg.MicOn?"系统 + 麦克风":"系统声音"):(cfg.MicOn?"仅麦克风":"静音"),1,"设备、音量和音轨");
            Tile("\uE714","视频编码",cfg.Codec=="H264"?"H.264  ·  "+cfg.Rate+" Mbps":cfg.Codec+"  ·  "+cfg.Rate+" Mbps",0,"修改编码器和码率");
        }
        Line fill;
        Ellipse needle;
        double x0,x1;
        void DrawWave(){
            Canvas box=At<Canvas>("Wave");
            double w=box.ActualWidth;
            if(w<550)return;
            box.Children.Clear();
            // 右侧为装饰曲线，下方刻度才对应实际回放缓存进度。
            var visual=new DrawingGroup();
            double left=w*.37,length=w-left;
            using(var dc=visual.Open()){
                var glow=new RadialGradientBrush(Color.FromArgb(55,27,187,209),Color.FromArgb(0,20,100,140));
                dc.DrawEllipse(glow,null,new Point(w*.796,111),w*.295,132);
                for(int layer=0;layer<2;layer++){
                    var grad=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5)};
                    grad.GradientStops.Add(new GradientStop(Color.FromArgb(0,63,156,251),0));
                    grad.GradientStops.Add(new GradientStop(Color.FromArgb(122,66,123,235),.28));
                    grad.GradientStops.Add(new GradientStop(layer==0?Color.FromArgb(153,78,156,248):Color.FromArgb(157,29,204,214),.56));
                    grad.GradientStops.Add(new GradientStop(layer==0?Color.FromArgb(90,66,170,242):Color.FromArgb(209,110,255,203),.78));
                    grad.GradientStops.Add(new GradientStop(Color.FromArgb(48,105,227,245),1));
                    for(int j=0;j<31;j++){
                        double z=j/30.0;
                        var path=new StreamGeometry();
                        using(var ctx=path.Open()){
                            for(int k=0;k<=220;k++){
                                double u=k/220.0,x=left+u*length;
                                double y;
                                if(layer==0)y=123+(16+28*u)*Math.Sin(12*u-2.4*z+1.3)+22*(z-.5)+12*Math.Cos(6*u+z);
                                else y=119+Math.Sin(12.2*u+1.85*z-1.65)*(12+32*u)-37*Math.Exp(-Math.Pow((u-.722-z*.08)/.109,2))+32*(z-.43);
                                if(k==0)ctx.BeginFigure(new Point(x,y),false,false);else ctx.LineTo(new Point(x,y),true,false);
                            }
                        }
                        path.Freeze();dc.DrawGeometry(null,new Pen(grad,j==0||j==30?1.45:.72),path);
                    }
                }
                x0=Math.Max(411,w*.50);x1=w-37;
                var ruler=new Pen(Ink("#6683A0"),1);
                for(int k=0;k<=40;k++){
                    double x=x0+(x1-x0)*k/40.0;
                    dc.DrawLine(ruler,new Point(x,k%10==0?184:189),new Point(x,194));
                }
                dc.DrawLine(new Pen(Ink("#6683A0"),1.25),new Point(x0,200),new Point(x1,200));
            }
            visual.Freeze();
            var art=new System.Windows.Shapes.Rectangle{Width=w,Height=247,RadiusX=18,RadiusY=18,
                Fill=new DrawingBrush(visual){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,w,247),Stretch=Stretch.Fill}};
            box.Children.Add(art);
            fill=new Line{Y1=200,Y2=200,Stroke=Ink("#73F9D6"),StrokeThickness=2.5};
            needle=new Ellipse{Height=8,Width=8,Fill=Ink("#80F7D2")};
            box.Children.Add(fill);box.Children.Add(needle);Canvas.SetTop(needle,196);
            for(int i=0;i<3;i++){
                double s=cfg.Seconds*(1-i*.5);
                var txt=Label(i==2?"现在":"−"+s.ToString("0.#")+" s",11,"#B6CBDD");
                txt.Width=66;txt.TextAlignment=i==0?TextAlignment.Left:i==1?TextAlignment.Center:TextAlignment.Right;
                Canvas.SetLeft(txt,x0+(x1-x0)*i/2-33*i);Canvas.SetTop(txt,207);box.Children.Add(txt);
            }
            Meter(0,false);
        }
        void Meter(double n,bool active){
            if(fill==null)return;
            fill.X1=x1-(x1-x0)*Math.Min(1,Math.Max(0,n));fill.X2=x1;
            needle.Opacity=active?1:.72;Canvas.SetLeft(needle,fill.X1-4);
        }
        void OpenFolder(){try{Directory.CreateDirectory(cfg.Folder);Process.Start("explorer.exe","\""+cfg.Folder+"\"");}catch(Exception e){Notice(e.Message,true);}}
        static void OpenMovie(string fn){Process.Start(new ProcessStartInfo(fn){UseShellExecute=true});}
        void Locate(string fn){try{Process.Start("explorer.exe","/select,\""+fn+"\"");}catch(Exception e){Notice(e.Message,true);}}
        void Reload(){
            if(page==2)return;
            var panel=At<StackPanel>(page==0?"Latest":"Clips");panel.Children.Clear();
            try{
                var folderInfo=new DirectoryInfo(cfg.Folder);
                var files=(test||!folderInfo.Exists?Enumerable.Empty<FileInfo>():folderInfo.EnumerateFiles("*.mp4")
                    .Where(f=>!f.Name.StartsWith(".flashback-") && string.Equals(f.Extension,".mp4",StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(f=>f.LastWriteTime).ToList();
                T("LibraryTitle").Text="片段库   ·   "+files.Count;
                T("OutputPath").Text=cfg.Folder;T("OutputPath").ToolTip=cfg.Folder;
                if(files.Count==0){
                    var stack=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,Orientation=Orientation.Horizontal};
                    Grid art=new Grid{Width=71,Height=59,Margin=new Thickness(0,0,20,0)};
                    var rear=new Border{Background=Ink("#CEE7E8"),CornerRadius=new CornerRadius(7),Width=53,Height=37,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new RotateTransform(-12),Margin=new Thickness(-10,-9,0,0)};
                    var front=new Border{Background=Ink("#EBF9F6"),BorderBrush=Ink("#77B8B3"),BorderThickness=new Thickness(1.3),Width=55,Height=39,CornerRadius=new CornerRadius(7),Margin=new Thickness(8,6,0,0)};
                    var play=Glyph("\uE768",18,"#14877F");play.HorizontalAlignment=HorizontalAlignment.Center;front.Child=play;
                    art.Children.Add(rear);art.Children.Add(front);stack.Children.Add(art);
                    var copy=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                    copy.Children.Add(Label("还没有保存的片段",15,"#2F4258",true));
                    var sub=Label("开始缓存后，按 "+Hotkey(cfg.SaveKey)+" 保存第一段回放。",13,"#68798E");sub.Margin=new Thickness(0,6,0,0);copy.Children.Add(sub);
                    stack.Children.Add(copy);
                    panel.Children.Add(Card(stack,new Thickness(12,24,12,24),new Thickness(0)));
                }else{
                    int shown=0;
                    Action more=null;
                    more=()=>{
                        int end=Math.Min(files.Count,shown+(page==0?3:40));
                        while(shown<end)panel.Children.Add(RowForFile(files[shown++]));
                        if(page==1&&shown<files.Count){
                            var b=new Button{Content="加载更多",Margin=new Thickness(0,5,0,7)};
                            b.Click+=(a,e)=>{panel.Children.Remove(b);more();};panel.Children.Add(b);
                        }
                    };
                    more();
                }
            }catch(Exception e){panel.Children.Add(Label("无法读取目录  ·  "+e.Message,13,"#994430"));}
        }
        Border RowForFile(FileInfo file){
            var line=new DockPanel();
            var play=new Button{ToolTip="播放片段",Background=Ink("#E0F5F0"),Content=Glyph("\uE768",17,"#13766C"),BorderThickness=new Thickness(0),Padding=new Thickness(13,10,13,10),Margin=new Thickness(0,0,14,0)};
            play.Click+=(a,b)=>Preview(file.FullName);line.Children.Add(play);
            var folder=new Button{ToolTip="在文件夹中显示",Content=Glyph("\uE8B7",17,"#47607D"),Style=(Style)Window.FindResource("flat")};
            folder.Click+=(a,b)=>Locate(file.FullName);DockPanel.SetDock(folder,Dock.Right);line.Children.Add(folder);
            var sz=Label((file.Length/1048576.0).ToString("N1")+" MB",13,"#5C7186");
            sz.Margin=new Thickness(12,0,20,0);DockPanel.SetDock(sz,Dock.Right);line.Children.Add(sz);
            var desc=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Cursor=Cursors.Hand};
            desc.Children.Add(Label(file.Name,14,"#22354A",true));desc.Children.Add(Label(file.LastWriteTime.ToString("yyyy-MM-dd   HH:mm:ss"),12,"#687B94"));
            desc.MouseLeftButtonUp+=(a,b)=>Preview(file.FullName);line.Children.Add(desc);
            return Card(line,new Thickness(15,10,10,10),new Thickness(0,0,0,7));
        }
        void Preview(string file){
            try{
                var player=new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Stretch=Stretch.Uniform,Volume=.7};
                var win=new Window{Owner=Window,Title=Path.GetFileName(file),Width=814,Height=530,MinWidth=560,MinHeight=300,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Ink("#0D1726"),Icon=Window.Icon};
                var outer=new DockPanel();win.Content=outer;
                var bar=new DockPanel{Background=Brushes.White,Margin=new Thickness(0),LastChildFill=true};
                DockPanel.SetDock(bar,Dock.Bottom);outer.Children.Add(bar);outer.Children.Add(player);
                var pause=new Button{Content="暂停",Width=68,Margin=new Thickness(10,8,6,8)};
                var slower=new Button{Content="1.0 ×",Width=70,Margin=new Thickness(0,8,6,8)};
                var external=new Button{Content="外部播放",Margin=new Thickness(4,8,10,8)};
                var duration=Label("00:00 / 00:00",12,"#23364B");duration.Margin=new Thickness(7,0,9,0);
                var seek=new Slider{Minimum=0,Maximum=1,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,10,0),IsMoveToPointEnabled=true};
                foreach(Button b in new[]{pause,slower,external})b.Style=(Style)Window.FindResource(typeof(Button));
                DockPanel.SetDock(external,Dock.Right);DockPanel.SetDock(duration,Dock.Right);
                bar.Children.Add(pause);bar.Children.Add(slower);bar.Children.Add(external);bar.Children.Add(duration);bar.Children.Add(seek);
                var pulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(200)};
                bool playing=true,busy=false;
                player.MediaOpened+=(a,b)=>{if(player.NaturalDuration.HasTimeSpan)seek.Maximum=player.NaturalDuration.TimeSpan.TotalSeconds;};
                player.MediaEnded+=(a,b)=>{player.Stop();playing=false;pause.Content="重播";};
                player.MediaFailed+=(a,b)=>{pulse.Stop();duration.Text="请用外部播放器";pause.IsEnabled=slower.IsEnabled=seek.IsEnabled=false;};
                pulse.Tick+=(a,b)=>{
                    if(!seek.IsMouseCaptureWithin){busy=true;seek.Value=player.Position.TotalSeconds;busy=false;}
                    duration.Text=Clock(seek.Value)+" / "+Clock(seek.Maximum);
                };
                seek.ValueChanged+=(a,b)=>{if(!busy)player.Position=TimeSpan.FromSeconds(seek.Value);};
                pause.Click+=(a,b)=>{playing=!playing;if(playing)player.Play();else player.Pause();pause.Content=playing?"暂停":"播放";};
                slower.Click+=(a,b)=>{double r=player.SpeedRatio;player.SpeedRatio=r==1?.5:r==.5?.25:r==.25?2:1;slower.Content=player.SpeedRatio.ToString("0.##")+" ×";};
                external.Click+=(a,b)=>{try{OpenMovie(file);win.Close();}catch(Exception ex){MessageBox.Show(win,ex.Message);}};
                win.Closed+=(a,b)=>{pulse.Stop();player.Close();};
                player.Source=new Uri(file);pulse.Start();player.Play();win.Show();
            }catch(Exception e){Notice(e.Message,true);}
        }
    }
}
