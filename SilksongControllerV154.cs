using System.Drawing;
using System.Drawing.Imaging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal static class SilksongController {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll", SetLastError=true)] static extern uint SendInput(uint count, INPUT[] inputs, int size); [DllImport("user32.dll",EntryPoint="SendInput",SetLastError=true)] static extern uint SendOne(uint count, ref INPUT input, int size); static readonly int InputSize=Marshal.SizeOf(typeof(INPUT)); static long keyAccepted=0; static InputResponseProbe inputProbe;
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion data; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion {
        [FieldOffset(0)] public KEYBDINPUT keyboard;
        [FieldOffset(0)] public MOUSEINPUT mouse;
    }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT {
        public ushort vk, scan;
        public uint flags, time;
        public UIntPtr extra;
    }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT {
        public int dx, dy;
        public uint mouseData, flags, time;
        public UIntPtr extra;
    }
    static readonly Dictionary<string,uint> Allowed = new Dictionary<string,uint>(StringComparer.OrdinalIgnoreCase) {
        {"A",65},{"D",68},{"W",87},{"S",83},{"SPACE",32},{"X",88},{"C",67},{"F",70},{"BIND",37},{"UP",38},{"DOWN",40},{"RIGHT",39},{"LEFT",37},{"ENTER",13},{"TAB",9},{"I",73},{"Q",81},{"M",77},{"J",74},{"T",84}
    };
    static bool FastGuard=true,Quiet=false; static IntPtr validatedWindow; static uint validatedPid; static long validatedAt; static long captureTicks,detectTicks; static int measuredFrames;
    static bool IsGameFocused() {
        uint id;
        IntPtr window=GetForegroundWindow();
        if(window==IntPtr.Zero) return false;
        GetWindowThreadProcessId(window,out id); long guardNow=Stopwatch.GetTimestamp(); if(FastGuard&&window==validatedWindow&&id==validatedPid&&guardNow-validatedAt<Stopwatch.Frequency/4)return true;
        try {
            using(var process=Process.GetProcessById((int)id)) {
                bool valid=String.Equals(process.ProcessName,"Hollow Knight Silksong",StringComparison.OrdinalIgnoreCase)&&process.MainWindowHandle==window; if(valid){validatedWindow=window;validatedPid=id;validatedAt=guardNow;}return valid;
            }
        } catch { return false; }
    }
    static void Key(uint vk,bool up) {
        uint scan=MapVirtualKey(vk,0);
        if(scan==0) throw new InvalidOperationException("No scan code.");
        INPUT input=new INPUT();
        input.type=1;
        input.data.keyboard.scan=(ushort)scan;
        input.data.keyboard.flags=8u | (vk>=37&&vk<=40?1u:0u) | (up?2u:0u);
        if(SendOne(1,ref input,InputSize)!=1)
            throw new InvalidOperationException("Input not accepted by Windows, error "+Marshal.GetLastWin32Error()); keyAccepted++; if(inputProbe!=null&&!up)inputProbe.Pressed(vk,Stopwatch.GetTimestamp());
    }
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    sealed class Step { public List<uint> Keys = new List<uint>(); public int Ms; public string Label; }
    static bool Parse(string[] args, int start, out List<Step> steps) {
        steps=new List<Step>();
        if(args.Length-start<1 || args.Length-start>10) return false;
        int total=0;
        for(int i=start;i<args.Length;i++) {
            string[] parts=args[i].Split(':');
            int ms;
            if(parts.Length!=2 || !Int32.TryParse(parts[1],out ms) || ms<50 || ms>1000) return false;
            total+=ms;
            if(total>5000) return false;
            Step step=new Step(); step.Ms=ms; step.Label=parts[0];
            if(!String.Equals(parts[0],"WAIT",StringComparison.OrdinalIgnoreCase)) {
                foreach(string keyName in parts[0].Split('+')) {
                    uint key;
                    if(!Allowed.TryGetValue(keyName,out key) || step.Keys.Contains(key)) return false;
                    step.Keys.Add(key);
                }
                if(step.Keys.Count>3 || (step.Keys.Contains(65u) && step.Keys.Contains(68u))
                    || (step.Keys.Contains(87u) && step.Keys.Contains(83u))) return false;
            }
            steps.Add(step);
        }
        return true;
    }
    static bool Safe() { return IsGameFocused() && (GetAsyncKeyState(27)&0x8000)==0; }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int left,top,right,bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x,y; }
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out RECT rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd,ref POINT pt);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    const int VW=640,VH=360; static byte[] rgbBuffer=new byte[VW*VH*3]; static bool[] pixelMask=new bool[VW*VH], visitedMask=new bool[VW*VH]; static int[] floodQueue=new int[VW*VH]; static byte[] grayBuffer=new byte[VW*VH]; static Bitmap captureBuffer=new Bitmap(VW,VH,PixelFormat.Format24bppRgb); static readonly HudTemporal144 hudTemporal=new HudTemporal144(); static int lastCaptureW,lastCaptureH;static BellShape occludedVisual;static readonly BurrowTracker145 burrow=new BurrowTracker145();static int LastHealth=-1,LastSilk=-1; static string LastMaskSamples="";
    sealed class Found {
        public int x,y,count,white,L,R,T,B;
        public override string ToString() { return "Hornet cloak center "+x+","+y+"/640x360; red="+count+"; head="+white; }
    }
    static int SilkPercent(byte[] rgb,int stride){
        // The silk gauge shifts vertically when the viewport aspect changes.
        // Find its densest seven adjacent rows within the measured HUD band.
        int best=0,rolling=0;int[] rows=new int[24];
        for(int y=48;y<72;y++){
            int white=0;
            for(int x=36;x<=62;x++){
                int i=(32+HudGuard.ShiftY+(int)Math.Round((y-32)*HudGuard.Scale))*stride+(68+HudGuard.ShiftX+(int)Math.Round((x-68)*HudGuard.Scale))*3,b=rgb[i],g=rgb[i+1],r=rgb[i+2];
                if(Math.Min(r,Math.Min(g,b))>185&&Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<48)white++;
            }
            rows[y-48]=white;rolling+=white;
            if(y>=55)rolling-=rows[y-55];
            if(y>=54)best=Math.Max(best,rolling);
        }
        return Math.Min(100,100*best/(27*7));
    }
    static int SilkFile(string path){using(var image=new Bitmap(path)){using(var scaled=new Bitmap(VW,VH,PixelFormat.Format24bppRgb)){using(var g=Graphics.FromImage(scaled))g.DrawImage(image,0,0,VW,VH);Detect(scaled);Console.WriteLine("SILK="+LastSilk+" HEALTH="+LastHealth);return 0;}}}
    static Found Detect(Bitmap scaled,bool bellOnly=false) {
        BitmapData bits=scaled.LockBits(new Rectangle(0,0,VW,VH),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        int stride=bits.Stride;
        if(rgbBuffer.Length!=Math.Abs(stride)*VH)rgbBuffer=new byte[Math.Abs(stride)*VH];byte[] rgb=rgbBuffer;
        try { Marshal.Copy(bits.Scan0,rgb,0,rgb.Length); } finally { scaled.UnlockBits(bits); }
        if(stride<=0) return null;
        int[] counts = new int[5];
        for(int slot=0;slot<5;slot++) {
            int cx=(int)Math.Round(68.0+slot*16.65);
            for(int hy=27;hy<=41;hy++) for(int hx=cx-5;hx<=cx+5;hx++) {
                int off=hy*stride+hx*3, b=rgb[off],g=rgb[off+1],r=rgb[off+2];
                if(Math.Min(r,Math.Min(g,b))>155 && Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<65) counts[slot]++;
            }
        }
        LastHealth=hudTemporal.Health(HudGuard.ReadAdaptive(rgb,stride,counts));
                LastMaskSamples=String.Join(",",Array.ConvertAll(counts,n=>n.ToString()));
        LastSilk=LastHealth<0||!SilkGauge147.Visible(rgb,stride,HudGuard.ShiftX,HudGuard.ShiftY,HudGuard.Scale)?-1:hudTemporal.Silk(SilkPercent(rgb,stride));

        bool[] red=pixelMask, visited=visitedMask;Array.Clear(red,0,red.Length);Array.Clear(visited,0,visited.Length);
        for(int y=65;y<VH-4;y++) for(int x=3;x<VW-3;x++) {
            int i=y*stride+x*3, b=rgb[i],g=rgb[i+1],r=rgb[i+2];
            red[y*VW+x]=r>135 && g<100 && r-g>65 && b>38 && b*10>=g*7 && r-b>35;
        }
        int[] queue=floodQueue; Found best=null; double bestScore=0;
        for(int y=65;y<VH-4;y++) for(int x=3;x<VW-3;x++) {
            int at=y*VW+x; if(!red[at]||visited[at]) continue;
            int head=0,tail=0, sx=0,sy=0,minX=x,maxX=x,minY=y,maxY=y; visited[at]=true;queue[tail++]=at;
            while(head<tail) {
                int p=queue[head++],px=p%VW,py=p/VW;
                sx+=px;sy+=py; minX=Math.Min(minX,px);maxX=Math.Max(maxX,px);minY=Math.Min(minY,py);maxY=Math.Max(maxY,py);
                
                for(int dir=0;dir<4;dir++){ int n=dir==0?p-1:dir==1?p+1:dir==2?p-VW:p+VW; if(n>=0&&n<red.Length&&Math.Abs(n%VW-px)+Math.Abs(n/VW-py)==1&&red[n]&&!visited[n]) {visited[n]=true;queue[tail++]=n;} }
            }
            if(tail<14||tail>2000||maxX-minX>100||maxY-minY>65) continue;
            int center=sx/tail,white=0;
            for(int wy=Math.Max(55,minY-55);wy<minY;wy++) for(int wx=Math.Max(0,center-34);wx<Math.Min(VW,center+35);wx++) {
                int i=wy*stride+wx*3,b=rgb[i],g=rgb[i+1],r=rgb[i+2];
                if(Math.Min(r,Math.Min(g,b))>178&&Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<48) white++;
            }
            if(white<10) continue;
            double score=tail*Math.Min(120,white);if(LastPlayer!=null){double dx=center-LastPlayer.x-CameraDx,dy=sy/(double)tail-LastPlayer.y-CameraDy;score*=.65+.35*Math.Exp(-(dx*dx+dy*dy)/12000);}
            if(score>bestScore){bestScore=score;best=new Found{x=center,y=sy/tail,count=tail,white=white,L=minX,R=maxX,T=minY,B=maxY};}
        }
        if(best==null){var q=HornetPose147.Recover(rgb,LastPlayer==null?-1:LastPlayer.x,LastPlayer==null?-1:LastPlayer.y);if(q!=null){best=new Found{x=q.X,y=q.Y,count=q.Red,white=q.White,L=q.L,R=q.R,T=q.T,B=q.B};}} if(!bellOnly){FindSkullCandidate(rgb,stride,best); if(MossFight)FindMossProjectile(rgb,stride,best); Terrain(rgb,stride,best);} TrackCamera(rgb,stride,best); if(!bellOnly&&templateActive)TrackEnemyTemplate(best); LastPlayer=best; return best;
    }

    static bool GenericEnemySearch, StationaryAirDefense, MossFight; static int ProjectileX=-1,ProjectileY=-1; static Found LastPlayer; static bool AirTargetSearch, LocalTargetSearch, VisuallyConfirmedPogo;
    static int EnemyX=-1,EnemyY=-1;
    static string EnemyNote="not confidently detected";
    static void FindSkullCandidate(byte[] rgb,int stride,Found player) {
        EnemyX=-1;EnemyY=-1;EnemyNote="not confidently detected";
        if(player==null) return;
        bool[] pale=pixelMask,seen=visitedMask;Array.Clear(pale,0,pale.Length);Array.Clear(seen,0,seen.Length);int[] q=floodQueue;
        int loY=Math.Max(75,player.y-((StationaryAirDefense||GenericEnemySearch)?115:80)), hiY=Math.Min(VH-5,player.y+(AirTargetSearch?82:22));
        for(int y=loY;y<hiY;y++) for(int x=3;x<VW-3;x++) {
            int i=y*stride+x*3,b=rgb[i],g=rgb[i+1],r=rgb[i+2];
            pale[y*VW+x]=r>=(MossFight?122:145)&&g>=(MossFight?88:110)&&b>=(MossFight?72:92)&&r-g>=5&&r-g<=95&&Math.Abs(g-b)<45;
        }
        double best=0;
        for(int y=loY;y<hiY;y++)for(int x=3;x<VW-3;x++){
            int at=y*VW+x;if(!pale[at]||seen[at])continue;
            int a=0,z=0,l=x,rgt=x,t=y,bottom=y;q[z++]=at;seen[at]=true;
            while(a<z){int p=q[a++],px=p%VW,py=p/VW;l=Math.Min(l,px);rgt=Math.Max(rgt,px);t=Math.Min(t,py);bottom=Math.Max(bottom,py);
                for(int d=0;d<4;d++){int n=d==0?p-1:d==1?p+1:d==2?p-VW:p+VW;
                    if(n>=0&&n<pale.Length&&Math.Abs(n%VW-px)+Math.Abs(n/VW-py)==1&&pale[n]&&!seen[n]){seen[n]=true;q[z++]=n;}
                }
            }
            int width=rgt-l+1,height=bottom-t+1,cx=(l+rgt)/2,cy=(t+bottom)/2; if(LocalTargetSearch&&Math.Abs(cx-player.x)>(MossFight?200:135))continue;
            if(GenericEnemySearch){if(z<45||z>14000||width<9||width>170||height<9||height>125||(Math.Abs(cx-player.x)<16&&cy>=player.y-35))continue;}else if(z<85||z>2200||width<15||width>70||height<15||height>55||(!StationaryAirDefense&&Math.Abs(cx-player.x)<(AirTargetSearch||LocalTargetSearch?10:25))||width*1.0/height<.7||width*1.0/height>2.4)continue;
            double fill=z/(double)(width*height);if(GenericEnemySearch){if(fill<.14||fill>.94)continue;}else if(fill<.30||fill>.92)continue;
            int left=0,right=0;
            for(int ey=t+height/3;ey<bottom-height/8;ey++)for(int ex=l+width/6;ex<rgt-width/6;ex++){
                int i=ey*stride+ex*3;if(Math.Max(rgb[i],Math.Max(rgb[i+1],rgb[i+2]))<65){
                    if(ex<cx-2)left++;else if(ex>cx+2)right++;
                }
            }
            if(GenericEnemySearch){if(left+right<4||left+right>z*.60)continue;}else if(left<5||right<5||left>z*.24||right>z*.24||Math.Max(left,right)>Math.Min(left,right)*4)continue;
            double score=GenericEnemySearch ? z*(1+Math.Min(100,left+right))/(1.0+Math.Abs(cy-player.y)*.04) : z*Math.Min(left,right)/(1.0+Math.Abs(cy-player.y+18)*.05); if(LocalTargetSearch)score/=1.0+Math.Abs(cx-player.x)*.09;
            if(score>best){best=score;EnemyX=cx;EnemyY=cy;EnemyNote="possible pale mask at "+cx+","+cy;}
        }
    }
    static void FindMossProjectile(byte[] rgb,int stride,Found player){
      ProjectileX=ProjectileY=-1; if(player==null)return;
      bool[] mask=pixelMask,seen=visitedMask; Array.Clear(mask,0,mask.Length);Array.Clear(seen,0,seen.Length);
      int minX=Math.Max(4,player.x-170),maxX=Math.Min(VW-4,player.x+171),minY=Math.Max(77,player.y-140),maxY=Math.Min(VH-4,player.y+40);
      for(int y=minY;y<maxY;y++)for(int x=minX;x<maxX;x++){
        int i=y*stride+x*3,r=rgb[i+2],g=rgb[i+1],b=rgb[i];
        mask[y*VW+x]=r>125&&g>135&&b<115&&g-b>65&&r-b>52&&g>=r*.85;
      }
      double score=0;int[] q=floodQueue;
      for(int y=minY;y<maxY;y++)for(int x=minX;x<maxX;x++){
        int at=y*VW+x;if(!mask[at]||seen[at])continue;
        int a=0,n=0,l=x,r=x,t=y,b=y,sx=0,sy=0;q[n++]=at;seen[at]=true;
        while(a<n){int p=q[a++],px=p%VW,py=p/VW;sx+=px;sy+=py;l=Math.Min(l,px);r=Math.Max(r,px);t=Math.Min(t,py);b=Math.Max(b,py);
          for(int j=0;j<4;j++){int z=j==0?p-1:j==1?p+1:j==2?p-VW:p+VW;if(z>=0&&z<mask.Length&&Math.Abs(z%VW-px)+Math.Abs(z/VW-py)==1&&mask[z]&&!seen[z]){q[n++]=z;seen[z]=true;}}
        }
        int w=r-l+1,h=b-t+1;if(n<25||n>1200||w<5||h<5||w>32||h>32||w*1.0/h<.60||w*1.0/h>1.6||n/(double)(w*h)<.33)continue;
        int cx=sx/n,cy=sy/n;double priority=n/(1.0+Math.Abs(cx-player.x)*.07+Math.Abs(cy-player.y)*.04);if(priority>score){score=priority;ProjectileX=cx;ProjectileY=cy;}
      }
    }
    // Camera-compensated, continuous target confirmation. Static scenery is not a target.
    sealed class TargetLock {
        public int X=-1,Y=-1,Frames,Motion;
        public void Reset(){X=Y=-1;Frames=Motion=0;}
        public void Push(int x,int y,int cameraX,int cameraY,bool cameraReliable){
            if(x<0||y<0){Reset();return;}
            int dx=x-X-(cameraReliable?cameraX:0),dy=y-Y-(cameraReliable?cameraY:0);
            if(X<0||Math.Abs(dx)>30||Math.Abs(dy)>28){Frames=1;Motion=0;}
            else {
                Frames=Math.Min(12,Frames+1);
                if(cameraReliable)Motion=Math.Min(80,Motion+Math.Max(0,Math.Abs(dx)+Math.Abs(dy)-2));
            }
            X=x;Y=y;
        }
        public bool Ready {get{return Frames>=3&&Motion>=8;}}
    }
    static void TrackTarget(TargetLock target){ target.Push(EnemyX,EnemyY,CameraDx,CameraDy,CameraVotes>=4); }
    static bool GroundReach(int dx,int dy){return Math.Abs(dx)>=12&&Math.Abs(dx)<=56&&dy>=-43&&dy<=20;}
    static bool PogoReach(int dx,int dy,int sign){return sign*dx>=12&&sign*dx<=78&&dy>=18&&dy<=82;}
    static bool TogglePause(){if(!IsGameFocused()||(GetAsyncKeyState(27)&0x8000)!=0)return false;Key(27,false);try{Thread.Sleep(65);}finally{Key(27,true);}Console.WriteLine("Escape sent to foreground Silksong only; verify pause state visually.");return true;}
    static int BattleLoop(int initialFacing,bool visuallyConfirmed,int durationMs,int maxStrikes){
        bool previousLocal=LocalTargetSearch;LocalTargetSearch=true;
        TargetLock target=new TargetLock();int facing=initialFacing,strikes=0,priorHealth=LastHealth,uncertain=0;long lastStrike=-500,lastMove=-500;
        Stopwatch timer=Stopwatch.StartNew();
        try{
            while(timer.ElapsedMilliseconds<durationMs&&strikes<maxStrikes){
                if(!Safe())return strikes;
                if(!Observe("Live combat")||LastPlayer==null){if(++uncertain>=4)return strikes;Thread.Sleep(24);continue;}uncertain=0;
                if(LastHealth<=1){Console.WriteLine("Critical health; stop combat for safe review.");return strikes;}
                if(LastHealth<priorHealth){Console.WriteLine("Damage detected: "+priorHealth+" -> "+LastHealth);priorHealth=LastHealth;if(LastHealth<=2&&LastSilk>=85){Heal(true);priorHealth=LastHealth;}}
                TrackTarget(target);int dx=target.X-LastPlayer.x,dy=target.Y-LastPlayer.y;
                bool confirmed=target.Ready||(visuallyConfirmed&&target.Frames>=2&&target.X>=0);
                if(!confirmed){Thread.Sleep(16);continue;}
                int want=dx<0?-1:1;long now=timer.ElapsedMilliseconds;
                if(Math.Abs(dx)>=9&&Math.Abs(dx)<=62&&dy>=-48&&dy<=32&&now-lastStrike>=280){
                    if(facing!=want){uint turn=want<0?65u:68u;int gap=FindGap(want);if(gap>=0&&gap<34){Thread.Sleep(15);continue;}if(!Safe())return strikes;Key(turn,false);try{Thread.Sleep(28);}finally{Key(turn,true);}facing=want;}
                    if(!Safe())return strikes;Key(88,false);try{Thread.Sleep(62);}finally{Key(88,true);}strikes++;lastStrike=timer.ElapsedMilliseconds;Console.WriteLine("Live strike "+strikes+" target="+dx+","+dy+" health="+LastHealth);
                }else if(visuallyConfirmed&&Math.Abs(dx)>62&&Math.Abs(dx)<=105&&Math.Abs(dy)<25&&now-lastMove>=220){
                    int gap=FindGap(want);if(gap<0||gap>80){uint k=want<0?65u:68u;if(!Safe())return strikes;Key(k,false);try{Thread.Sleep(95);}finally{Key(k,true);}facing=want;lastMove=timer.ElapsedMilliseconds;}
                }
                Thread.Sleep(15);
            }
            return strikes;
        }finally{LocalTargetSearch=previousLocal;}
    }
    static int FightLocal(){
        if(!Safe()||!Observe("Fight starting")||LastHealth<2)return 6;
        int count=BattleLoop(0,false,3500,5);Console.WriteLine("Local combat strikes="+count);return count>0?0:8;
    }
    static int FightAndPause(string direction){
        int sign=direction=="A"?-1:direction=="D"?1:0;if(sign==0)return 2;
        if(!Safe()||!Observe("Fight starting")||LastHealth<2)return 6;
        try{int count=BattleLoop(sign,true,5200,8);Console.WriteLine("Live fight strikes="+count);return count>0?0:8;}finally{TogglePause();}
    }
    static int SelfTest(){
        int n=0;Action<bool,string> check=(ok,name)=>{if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);n++;};
        TargetLock t=new TargetLock();t.Push(100,120,0,0,true);t.Push(105,120,5,0,true);t.Push(110,120,5,0,true);check(!t.Ready,"camera-only movement rejected");
        t.Reset();t.Push(100,120,0,0,true);t.Push(108,120,0,0,true);t.Push(116,120,0,0,true);check(t.Ready,"moving nearby target tracked");
        t.Push(210,200,0,0,true);check(!t.Ready,"target jump resets confidence");t.Push(-1,-1,0,0,true);check(t.X==-1&&t.Frames==0,"lost target resets");
        check(GroundReach(30,-12)&&!GroundReach(85,0)&&!GroundReach(3,0),"ground reach bounds");
        check(PogoReach(35,45,1)&&PogoReach(-35,45,-1)&&!PogoReach(-35,45,1)&&!PogoReach(35,-40,1),"directional downward reach");
        check(!PogoReach(35,100,1)&&!PogoReach(90,45,1),"out-of-range pogo rejected");check(LandingSupport(100,100,100,100)&&!LandingSupport(10,100,100,100)&&!LandingSupport(100,100,100,0),"landing support rejects gaps and weak edges");Console.WriteLine("Self tests passed: "+n);return 0;
    }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h,IntPtr dc);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr h,int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst,int dx,int dy,int dw,int dh,IntPtr src,int sx,int sy,int sw,int sh,uint rop);
    // The game letterboxes narrow windows to a minimum 16:10 playfield.
    // Normalise that active rectangle, not the title bar or blank bands.
    static Rectangle GameViewport(int w,int h){
        if(w<=0||h<=0)return Rectangle.Empty;
        const double minAspect=1.6,maxAspect=16.0/9.0;
        double ratio=(double)w/h;
        if(ratio<minAspect){int height=(int)Math.Round(w/minAspect);return new Rectangle(0,(h-height)/2,w,height);}
        if(ratio>maxAspect+.08){int width=(int)Math.Round(h*maxAspect);return new Rectangle((w-width)/2,0,width,h);}
        return new Rectangle(0,0,w,h);
    }
    static int ViewportTest(){
      foreach(var size in new[]{new Size(1920,1080),new Size(1280,720),new Size(1070,770),new Size(1440,1080),new Size(3440,1440)}){
        var r=GameViewport(size.Width,size.Height);
        if(r.Width<=0||r.Height<=0||r.Left<0||r.Top<0||r.Right>size.Width||r.Bottom>size.Height||Math.Abs((double)r.Width/r.Height-1.7)>.16)return 1;
        Console.WriteLine(size+" -> "+r);
      }return 0;
    }
    static int FastFrames,SlowFrames;
    static bool FastCapture(Bitmap scaled,IntPtr wnd,POINT pt,int w,int h) {
        if(!IsGameFocused()||GetForegroundWindow()!=wnd)return false;
        IntPtr screen=GetDC(IntPtr.Zero);if(screen==IntPtr.Zero)return false;
        try{
            using(Graphics g=Graphics.FromImage(scaled)){
                IntPtr dst=g.GetHdc();
                try {
                    SetStretchBltMode(dst,3);
                    return StretchBlt(dst,0,0,VW,VH,screen,pt.x,pt.y,w,h,0x00CC0020u);
                }finally{g.ReleaseHdc(dst);}
            }
        }finally{ReleaseDC(IntPtr.Zero,screen);}
    } 
    static bool Observe(string label) {
        if(!IsGameFocused()) { Console.WriteLine("Vision stopped: game is not focused."); return false; }
        Stopwatch sw=Stopwatch.StartNew();
        try {
            IntPtr wnd=GetForegroundWindow();
            RECT rect; POINT pt=new POINT();
            if(!GetClientRect(wnd,out rect)||!ClientToScreen(wnd,ref pt)) return false;
            int w=rect.right-rect.left,h=rect.bottom-rect.top; Rectangle play=GameViewport(w,h);if(w!=lastCaptureW||h!=lastCaptureH){lastCaptureW=w;lastCaptureH=h;HudGuard.ResetLayout();hudTemporal.Reset();}pt.x+=play.X;pt.y+=play.Y;w=play.Width;h=play.Height;
            if(w<640||h<360||w>7680||h>4320) {Console.WriteLine("Vision: unsupported viewport.");return false;}
            { Bitmap scaled=captureBuffer;
                if(!IsGameFocused()||GetForegroundWindow()!=wnd) return false;
                if(FastCapture(scaled,wnd,pt,w,h))FastFrames++;
                else{
                    if(!IsGameFocused()||GetForegroundWindow()!=wnd)return false;
                    using(Bitmap frame=new Bitmap(w,h,PixelFormat.Format24bppRgb)){
                        using(Graphics g=Graphics.FromImage(frame))g.CopyFromScreen(pt.x,pt.y,0,0,new Size(w,h),CopyPixelOperation.SourceCopy);
                        if(!IsGameFocused()||GetForegroundWindow()!=wnd)return false;
                        using(Graphics g=Graphics.FromImage(scaled)){
                            g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.Bilinear;g.DrawImage(frame,0,0,VW,VH);
                        }
                    }
                    SlowFrames++;
                }
                if(!IsGameFocused()||GetForegroundWindow()!=wnd)return false;
                long cap=sw.ElapsedTicks; Found found=Detect(scaled,label=="Bell frame"); if(Quiet){captureTicks+=cap;detectTicks+=sw.ElapsedTicks-cap;measuredFrames++;}
                if(!Quiet)Console.WriteLine(label+": "+(found==null?"Hornet not confidently located.":found.ToString())+"; enemy="+EnemyNote+"; health masks="+LastHealth+"/5; samples="+LastMaskSamples+"; vision="+sw.ElapsedMilliseconds+"ms");
                return found!=null;
            }
        } catch(Exception e) {Console.WriteLine("Vision failed: "+e.Message);return false;}
    }
    static byte[] priorGray;
    static int CameraDx, CameraDy, CameraVotes; static bool CameraStill;
    static int GrayDiff(byte[] a,byte[] b,int x,int y,int dx,int dy,int cap=Int32.MaxValue) {
        int error=0;
        for(int ky=-4;ky<=4;ky+=2) for(int kx=-4;kx<=4;kx+=2)
            {error+=Math.Abs(a[(y+ky)*VW+x+kx]-b[(y+dy+ky)*VW+x+dx+kx]);if(error>=cap)return cap;}
        return error;
    }
    static void TrackCamera(byte[] rgb,int stride,Found player) {
        byte[] now=grayBuffer;
        for(int y=0;y<VH;y++)for(int x=0;x<VW;x++){
            int i=y*stride+x*3;now[y*VW+x]=(byte)((rgb[i]+2*rgb[i+1]+rgb[i+2])/4);
        }
        CameraDx=CameraDy=CameraVotes=0; CameraStill=false;
        if(priorGray!=null) {
            long change=0;int sampled=0;
            for(int y=85;y<280;y+=5)for(int x=20;x<VW-20;x+=5){
                if(player!=null&&Math.Abs(x-player.x)<60&&Math.Abs(y-player.y)<65)continue;
                int p=y*VW+x;
                if(priorGray[p]<15&&now[p]<15)continue;
                change+=Math.Abs(priorGray[p]-now[p]);sampled++;
            }
            CameraStill=sampled>100&&change/(double)sampled<2.0;
            if(CameraStill){CameraVotes=8;grayBuffer=priorGray;priorGray=now;return;} var xs=new List<int>(); var ys=new List<int>();
            for(int y=85;y<260;y+=38)for(int x=55;x<VW-55;x+=65) {
                if(player!=null&&Math.Abs(x-player.x)<55&&Math.Abs(y-player.y)<70)continue;
                if(LastPlayer!=null&&Math.Abs(x-LastPlayer.x)<55&&Math.Abs(y-LastPlayer.y)<70)continue;
                int min=255,max=0;for(int ky=-4;ky<=4;ky+=2)for(int kx=-4;kx<=4;kx+=2){
                    int p=priorGray[(y+ky)*VW+x+kx];min=Math.Min(min,p);max=Math.Max(max,p);
                }
                if(max-min<35)continue;
                int err=int.MaxValue,bx=0,by=0;
                for(int dy=-24;dy<=24;dy+=4)for(int dx=-40;dx<=40;dx+=4) {
                    int cost=GrayDiff(priorGray,now,x,y,dx,dy,err);
                    if(cost<err){err=cost;bx=dx;by=dy;}
                }
                int cx=bx,cy=by;
                for(int dy=cy-3;dy<=cy+3;dy++)for(int dx=cx-3;dx<=cx+3;dx++){
                    int cost=GrayDiff(priorGray,now,x,y,dx,dy,err);
                    if(cost<err){err=cost;bx=dx;by=dy;}
                }
                if(err<190){xs.Add(bx);ys.Add(by);}
            }
            if(xs.Count>=5){
                xs.Sort();ys.Sort();int mx=xs[xs.Count/2],my=ys[ys.Count/2];
                int votes=0;foreach(int x in xs)if(Math.Abs(x-mx)<=4)votes++;
                if(votes>=4&&votes*2>=xs.Count){CameraDx=mx;CameraDy=my;CameraVotes=votes;}
            }
        }
        grayBuffer=priorGray??new byte[VW*VH];priorGray=now;
    }
    static int Navigate(string direction,bool allowJump) {
        uint key;if(!Allowed.TryGetValue(direction,out key)||(key!=65&&key!=68))return 2;
        if(!Safe()||!Observe("Navigation start")||LastHealth<1)return 6; if(LastHealth<=2&&LastSilk>=85)Heal(false); if(LastHealth<1)return 6;
        int health=LastHealth, lastX=LastPlayer.x, lastY=LastPlayer.y, sign=key==65?-1:1, stalls=0,jumps=0,progress=0,attacks=0; int initialGap=FindGap(sign); if(initialGap>=0&&initialGap<=60){Console.WriteLine("Danger: nearby gap at "+initialGap+". Standing still; no input sent.");return 9;}
        int priorEx=-1,priorEy=-1,track=0,targetMotion=0,occlusionRecoveries=0; bool down=false,jump=false,attack=false; long jumpUntil=0,attackUntil=0,lastJump=-1000,lastAttack=-1000;
        Stopwatch clock=Stopwatch.StartNew();
        try {
            if(!Safe())return 4; Key(key,false);down=true;
            while(clock.ElapsedMilliseconds<4500){
                if(!Safe())return 4;
                long now=clock.ElapsedMilliseconds;
                if(jump&&now>=jumpUntil){Key(32,true);jump=false;}
                if(attack&&now>=attackUntil){Key(88,true);attack=false;}
                Thread.Sleep(20);
                if(!Safe())return 4;
                bool visible=Observe("Navigate frame");
                if(!visible||LastPlayer==null){
                    if(LastHealth<health||LavaShare>22||lastX<35||lastX>VW-35||occlusionRecoveries>=2){
                        Console.WriteLine("Navigation stops on transition or uncertain health.");return 7;
                    }
                    occlusionRecoveries++;
                    if(!Safe())return 4;
                    if(jump){Key(32,true);jump=false;}
                    if(attack){Key(88,true);attack=false;}
                    Console.WriteLine("Brief visual obstruction; trying one short walking recovery.");
                    Thread.Sleep(110);
                    if(!Safe()||!Observe("Occlusion recheck")||LastPlayer==null||LastHealth<health){
                        Console.WriteLine("Navigation stops: character not reacquired.");return 7;
                    }
                    lastX=LastPlayer.x;lastY=LastPlayer.y;stalls=0;track=0;priorEx=-1;
                    Console.WriteLine("Character reacquired; no jump or strike during obstruction.");
                    continue;
                }
                if(LastHealth<health){Console.WriteLine("Navigation stops: damage.");return 7;}
                now=clock.ElapsedMilliseconds;
                int gap=FindGap(sign);
                if(gap>=0&&gap<=60&&!jump){Console.WriteLine("Danger: gap approximately "+gap+"px ahead. Walking stopped.");return 9;}
                int dx=LastPlayer.x-lastX-(CameraVotes>=4?CameraDx:0);
                int dy=LastPlayer.y-lastY-(CameraVotes>=4?CameraDy:0);
                lastX=LastPlayer.x;lastY=LastPlayer.y;
                if(Math.Abs(dx)<65)progress+=sign*dx;
                if(sign*dx<3&&Math.Abs(dy)<7&&!jump&&now-lastJump>1100&&(CameraStill||(CameraVotes>=4&&Math.Abs(CameraDx)<=2)))stalls++;else stalls=0;
                Console.WriteLine("Feedback: dx="+dx+" dy="+dy+" camera="+CameraDx+","+CameraDy+" votes="+CameraVotes+" progress="+progress+" stall="+stalls);
                if(stalls>=16){
                    if(!allowJump||jumps>=1){Console.WriteLine("Stopped: persistent obstacle; no repeated jumping.");break;}
                    if(!Safe())return 4;
                    Key(32,false);jump=true;jumpUntil=now+330;lastJump=now;jumps++;stalls=0;
                    Console.WriteLine("Obstacle recovery jump "+jumps);
                }
                if(EnemyX>=0){
                    int ex=EnemyX-priorEx-CameraDx,ey=EnemyY-priorEy-CameraDy;
                    if(priorEx>=0&&Math.Abs(ex)<35&&Math.Abs(ey)<35){track++;targetMotion+=Math.Abs(ex)+Math.Abs(ey);}
                    else {track=1;targetMotion=0;}
                    priorEx=EnemyX;priorEy=EnemyY;
                }else{track=0;targetMotion=0;priorEx=-1;priorEy=-1;}
                if(track>=3&&targetMotion>=10&&EnemyX>=0&&sign*(EnemyX-LastPlayer.x)>=18&&sign*(EnemyX-LastPlayer.x)<=50&&Math.Abs(EnemyY-LastPlayer.y+18)<25&&now-lastAttack>420&&attacks<3){
                    if(!Safe())return 4;
                    Key(88,false);attack=true;attackUntil=now+70;lastAttack=now;attacks++;
                    Console.WriteLine("Nearby possible target: strike "+attacks);
                }
            }
            Console.WriteLine("Navigation finished; estimated signed movement="+progress+"; jumps="+jumps+"; attacks="+attacks);return 0;
        } finally {
            if(attack)try{Key(88,true);}catch{}
            if(jump)try{Key(32,true);}catch{}
            if(down)try{Key(key,true);}catch{}
        }
    } 
    static bool PogoTargetReady(TargetLock target){return target.Ready||(VisuallyConfirmedPogo&&target.Frames>=4&&target.X>=0);}
    static int Pogo(string direction) {
        uint move=0;if(!String.Equals(direction,"WAIT",StringComparison.OrdinalIgnoreCase)&&(!Allowed.TryGetValue(direction,out move)||(move!=65&&move!=68)))return 2;
        LocalTargetSearch=true;AirTargetSearch=true;
        if(!Safe()||!Observe("Pogo starting")||LastHealth<2||LastPlayer==null)return 6;
        int health=LastHealth,prevY=LastPlayer.y,totalY=0,peak=0,downFrames=0,upFrames=0,sign=move==65?-1:1;
        bool moving=false,jump=false,s=false,x=false,attacked=false,bounced=false;long attackAt=0;TargetLock target=new TargetLock();
        try {
            Stopwatch scan=Stopwatch.StartNew();
            while(scan.ElapsedMilliseconds<1200&&!PogoTargetReady(target)){if(!Safe()||!Observe("Pogo acquire")||LastHealth<health)return 7;TrackTarget(target);Thread.Sleep(22);}
            if(!PogoTargetReady(target)||Math.Abs(target.X-LastPlayer.x)>125){Console.WriteLine("No confirmed nearby target; no jump.");return 8;}
            if(move==0){sign=target.X<LastPlayer.x?-1:1;move=sign<0?65u:68u;}
            int edge=FindGap(sign);if(edge>=0&&edge<60){Console.WriteLine("Nearby gap; use separately verified gap crossing.");return 8;}
            if(sign*(target.X-LastPlayer.x)<=0){Console.WriteLine("Target is not in requested direction.");return 8;}
            if(!Safe())return 4;Key(move,false);moving=true;Key(32,false);jump=true;Stopwatch timer=Stopwatch.StartNew();
            int descentFrames=0;int previousDyTarget=target.Y-LastPlayer.y;
            while(timer.ElapsedMilliseconds<1800){
                if(!Safe())return 4;long t=timer.ElapsedMilliseconds;
                if(jump&&t>370){Key(32,true);jump=false;}
                if(moving&&t>260){Key(move,true);moving=false;}
                if(x&&t-attackAt>85){Key(88,true);x=false;}
                if(s&&t-attackAt>150){Key(83,true);s=false;}
                Thread.Sleep(16);
                if(!Safe()||!Observe("Pogo scan")||LastPlayer==null||LastHealth<health)return 7;
                t=timer.ElapsedMilliseconds;TrackTarget(target);
                bool cameraReliable=CameraVotes>=4;int dy=LastPlayer.y-prevY-(cameraReliable?CameraDy:0);prevY=LastPlayer.y;
                if(cameraReliable&&Math.Abs(dy)<70)totalY+=dy;peak=Math.Min(peak,totalY);
                int dxTarget=target.X-LastPlayer.x,dyTarget=target.Y-LastPlayer.y;
                if(moving&&target.X>=0&&sign*dxTarget<=43){Key(move,true);moving=false;}
                if(cameraReliable&&dy>=2)descentFrames++;else if(dy<0)descentFrames=0;
                bool relativeDescent=target.X>=0&&previousDyTarget-dyTarget>=3;previousDyTarget=dyTarget;
                if(!attacked&&t>=230&&peak<-18&&totalY<-12&&(descentFrames>=1||relativeDescent)&&PogoTargetReady(target)&&PogoReach(dxTarget,dyTarget,sign)){
                    if(!Safe())return 4;if(jump){Key(32,true);jump=false;}if(moving){Key(move,true);moving=false;}
                    Key(83,false);s=true;Thread.Sleep(18);if(!Safe())return 4;Key(88,false);x=true;attackAt=timer.ElapsedMilliseconds;attacked=true;
                    Console.WriteLine("Target-confirmed descending strike at "+attackAt+" ms; target offset="+dxTarget+","+dyTarget);
                }
                if(attacked&&cameraReliable&&t-attackAt>30){if(dy>=4){downFrames++;upFrames=0;}else if((downFrames>=1||descentFrames>=1)&&dy<=-5&&totalY<-8){upFrames++;if(upFrames>=2)bounced=true;}else if(dy>0)upFrames=0;}
                Console.WriteLine("Pogo feedback: dy="+dy+" relativeY="+totalY+" targetOffset="+dxTarget+","+dyTarget+" frames="+target.Frames+" motion="+target.Motion+" rebound="+bounced);
                if(bounced)break;if(t>750&&totalY>=-10&&Math.Abs(dy)<4)break;
            }
            Console.WriteLine("Pogo: strike="+attacked+" visual upward reversal="+bounced+"; max relative height="+(-peak));return bounced?0:8;
        }finally {AirTargetSearch=false;LocalTargetSearch=false;if(x)try{Key(88,true);}catch{}if(s)try{Key(83,true);}catch{}if(jump)try{Key(32,true);}catch{}if(moving)try{Key(move,true);}catch{}}
    }
    static int ScanTargets() {
        if(!Safe())return 4;
        int px=-1,py=-1,track=0,motion=0,confirmed=0; int health=-1;
        Stopwatch timer=Stopwatch.StartNew();
        while(timer.ElapsedMilliseconds<2400) {
            if(!Safe()||!Observe("Passive enemy scan"))return 7;
            if(health<0)health=LastHealth;if(LastHealth<health)return 7;
            if(EnemyX>=0){
                int ex=EnemyX-px-CameraDx,ey=EnemyY-py-CameraDy;
                if(px>=0&&Math.Abs(ex)<28&&Math.Abs(ey)<28){track++;motion+=Math.Abs(ex)+Math.Abs(ey);}
                else{track=1;motion=0;}
                px=EnemyX;py=EnemyY;
                if(track>=3&&motion>=10){confirmed++;Console.WriteLine("Moving candidate tracked: "+px+","+py+" after "+track+" frames");}
            }else{track=0;motion=0;px=py=-1;}
            Thread.Sleep(85);
        }
        Console.WriteLine("Passive scan ended; moving candidate observations="+confirmed);return 0;
    } 
    static int LavaShare; static int[] GroundProfile=new int[81], EdgeProfile=new int[81]; static int RightGap=-1,LeftGap=-1; static int TerrainY, TerrainAnchor=-1;
    static void Terrain(byte[] rgb,int stride,Found player) {
        LavaShare=0;TerrainY=-1;RightGap=LeftGap=-1;if(player==null)return;
        int hot=0,total=0;
        for(int y=VH-28;y<VH-3;y+=2)for(int x=0;x<VW;x+=3){
            int i=y*stride+x*3,r=rgb[i+2],g=rgb[i+1],b=rgb[i];total++;
            if(r>190&&g>50&&r-b>90&&g-b>20)hot++;
        }
        LavaShare=100*hot/Math.Max(1,total);
        TerrainY=TerrainAnchor>=0?TerrainAnchor:Math.Min(VH-22,player.y+24);
        for(int k=-40;k<=40;k++){
            int cx=player.x+k*6,solid=0,n=0;
            if(cx<3||cx>=VW-3){GroundProfile[k+40]=EdgeProfile[k+40]=-1;continue;}
            for(int y=Math.Max(0,TerrainY+2);y<Math.Min(VH,TerrainY+19);y++)for(int x=cx-2;x<=cx+2;x++){
                int i=y*stride+x*3,r=rgb[i+2],g=rgb[i+1],b=rgb[i];n++;
                if(r<120||(b*100>r*47&&g*100>r*55))solid++;
            }
                        GroundProfile[k+40]=100*solid/Math.Max(n,1);
            int strong=0;
            for(int x=cx-2;x<=cx+2;x++){
                int contrast=0;
                for(int y=Math.Max(4,TerrainY-5);y<Math.Min(VH-4,TerrainY+8);y++){
                    int i=(y-2)*stride+x*3,j=(y+2)*stride+x*3;
                    int d=Math.Abs(rgb[i]-rgb[j])+Math.Abs(rgb[i+1]-rgb[j+1])+Math.Abs(rgb[i+2]-rgb[j+2]);
                    contrast=Math.Max(contrast,d);
                }
                if(contrast>=48)strong++;
            }
            EdgeProfile[k+40]=strong*20;
        }
    }
    static int FindGap(int sign){
        if(LavaShare<22)return -1;
        int support=0,empty=0;
        for(int i=2;i<=35;i++){
            int at=40+sign*i;
            if(EdgeProfile[at]<0)break;
            if(EdgeProfile[at]>=40||GroundProfile[at]>=45){support++;empty=0;}
            else {
                empty++;
                if(empty>=4&&(support>=2||i<=5))return (i-empty+1)*6;
            }
        }
        return -1;
    }
    static string TerrainSummary() {
        if(TerrainY<0)return "ground unknown";
        RightGap=FindGap(1);LeftGap=FindGap(-1);return "warm lower screen="+LavaShare+"%; foot estimate="+TerrainY+"; tentative edge L/R="+LeftGap+"/"+RightGap+"; support [-120..240]="+String.Join(",",Array.ConvertAll(CopyGround(),n=>n.ToString()))+"; edge confidence="+String.Join(",",Array.ConvertAll(EdgeProfile,n=>n.ToString()));
    }
    static int VisionLive() {
        if(!Safe())return 4;
        Stopwatch sw=Stopwatch.StartNew(); int frames=0,located=0,targets=0,minHealth=5;
        while(sw.ElapsedMilliseconds<5000&&Safe()) {
            if(Observe("Live "+sw.ElapsedMilliseconds+"ms"))located++;
            frames++;if(EnemyX>=0)targets++;if(TerrainY>=0)minHealth=Math.Min(minHealth,LastHealth);
            if(frames%10==0)Console.WriteLine(TerrainSummary());
            Thread.Sleep(5);
        }
        Console.WriteLine("LIVE SESSION: "+frames+" frames; "+Math.Round(frames*1000.0/Math.Max(1,sw.ElapsedMilliseconds),1)+" fps; player="+located+"; enemy candidates="+targets+"; minimum health="+minHealth+"; fast="+FastFrames+" fallback="+SlowFrames+"; no inputs sent.");
        return frames>0?0:4;
    } 
    static int[] CopyGround(){int[] r=new int[61];Array.Copy(GroundProfile,20,r,0,61);return r;} 
    static int LandingDistance(int sign,int gap) {
        if(gap<0)return -1;
        int run=0;
        for(int i=Math.Max(2,gap/6+4);i<=38;i++){
            int at=40+sign*i;
            if(at<0||at>=GroundProfile.Length||GroundProfile[at]<0)break;
            if(GroundProfile[at]>=63){run++;if(run>=3)return (i-2)*6;}
            else run=0;
        }
        return -1;
    }
    static bool templateActive; static int templateX,templateY,templateLost;
    static int[] templatePixels=new int[81]; static int templateMean;
    static bool BeginEnemyTemplate(int x,int y){
        if(priorGray==null||x<16||x>=VW-16||y<16||y>=VH-16)return false;
        int j=0,sum=0,min=255,max=0;
        for(int dy=-12;dy<=12;dy+=3)for(int dx=-12;dx<=12;dx+=3){
            int v=priorGray[(y+dy)*VW+x+dx];templatePixels[j++]=v;sum+=v;min=Math.Min(min,v);max=Math.Max(max,v);
        }
        if(max-min<75)return false;
        templateMean=sum/81;templateX=x;templateY=y;templateLost=0;templateActive=true;return true;
    }
    static int TemplateCost(int x,int y){
        int sum=0,j=0,err=0;
        for(int dy=-12;dy<=12;dy+=3)for(int dx=-12;dx<=12;dx+=3)sum+=priorGray[(y+dy)*VW+x+dx];
        int mean=sum/81;
        for(int dy=-12;dy<=12;dy+=3)for(int dx=-12;dx<=12;dx+=3){
            int v=priorGray[(y+dy)*VW+x+dx];err+=Math.Abs((v-mean)-(templatePixels[j++]-templateMean));
        }
        return err/81;
    }
    static void TrackEnemyTemplate(Found player){
        if(player==null||priorGray==null)return;
        int predictedX=templateX+CameraDx,predictedY=templateY+CameraDy,best=999,bx=-1,by=-1;
        int range=templateLost>0?58:42;
        for(int y=Math.Max(13,predictedY-range);y<=Math.Min(VH-14,predictedY+range);y+=4)
        for(int x=Math.Max(13,predictedX-range);x<=Math.Min(VW-14,predictedX+range);x+=4){
            if(Math.Abs(x-player.x)<13&&Math.Abs(y-player.y)<45)continue;
            int cost=TemplateCost(x,y)+((Math.Abs(x-predictedX)+Math.Abs(y-predictedY))/18);
            if(cost<best){best=cost;bx=x;by=y;}
        }
        if(bx>=0&&best<=24){
            int cx=bx,cy=by;
            for(int y=Math.Max(13,cy-3);y<=Math.Min(VH-14,cy+3);y++)
            for(int x=Math.Max(13,cx-3);x<=Math.Min(VW-14,cx+3);x++){
                int cost=TemplateCost(x,y);if(cost<best){best=cost;bx=x;by=y;}
            }
            if(best<=17){
                templateLost=0;templateX=bx;templateY=by;
                if(EnemyX<0||Math.Abs(EnemyX-bx)<35){EnemyX=bx;EnemyY=by;EnemyNote="tracked mask at "+bx+","+by+" cost="+best;}
                return;
            }
        }
        if(EnemyX>=0&&Math.Abs(EnemyX-predictedX)<35&&Math.Abs(EnemyY-predictedY)<35){
            templateX=EnemyX;templateY=EnemyY;templateLost=0;return;
        }
        templateLost++;if(templateLost>4)templateActive=false;
    } 
    static int LandingCombat(int sign) { return BattleLoop(sign,true,3100,5); }
    static bool LandingSupport(int left,int center,int right,int edge){return left>=55&&center>=62&&right>=55&&edge>=40;}
    static bool VerifyLanding(int initialHealth){
        int stable=0,px=-1,py=-1;Stopwatch timer=Stopwatch.StartNew();
        while(timer.ElapsedMilliseconds<850){
            if(!Safe()||!Observe("Landing verification")||LastPlayer==null||LastHealth<initialHealth||LastHealth<1)return false;
            bool floor=LandingSupport(GroundProfile[38],GroundProfile[40],GroundProfile[42],EdgeProfile[40]);
            bool still=px>=0&&CameraVotes>=4&&Math.Abs(LastPlayer.x-px-CameraDx)<=7&&Math.Abs(LastPlayer.y-py-CameraDy)<=5;
            if(floor&&still)stable++;else stable=0;px=LastPlayer.x;py=LastPlayer.y;
            Console.WriteLine("Stable landing samples="+stable+" support="+floor+" health="+LastHealth);
            if(stable>=4)return true;Thread.Sleep(40);
        }
        return false;
    }
    static int CrossGap(string direction) {
        uint key;if(!Allowed.TryGetValue(direction,out key)||(key!=65&&key!=68))return 2;
        int sign=key==65?-1:1;
        if(!Safe()||!Observe("Gap start"))return 6; if(LastHealth<=3&&LastSilk>=85)Heal(false); if(LastHealth<1)return 6;
        int health=LastHealth,gap=FindGap(sign),landing=LandingDistance(sign,gap); TerrainAnchor=TerrainY;
                Console.WriteLine("Gap approach: edge="+gap+" landing="+landing+" heat="+LavaShare);
        bool knownTarget=false;
        if(landing>=0){
            for(int i=0;i<5&&!knownTarget;i++){
                if(EnemyX>=0&&sign*(EnemyX-LastPlayer.x)>=landing-15&&sign*(EnemyX-LastPlayer.x)<=landing+105){
                    knownTarget=BeginEnemyTemplate(EnemyX,EnemyY);
                    if(knownTarget)Console.WriteLine("Target appearance acquired before takeoff.");
                }
                if(!knownTarget){Thread.Sleep(40);if(!Safe()||!Observe("Target acquire")||LastHealth<health)return 7;}
            }
        }
        if(gap<12||gap>100||landing<0||landing-gap>145){Console.WriteLine("No confident landing platform; no jump.");return 8;}
        bool moving=false,jumping=false,diving=false,striking=false,pogoSent=false,groundStrike=false; int tx=-1,ty=-1,targetFrames=0; long strikeAt=0;
        Stopwatch timer=Stopwatch.StartNew();
        try{
            if(!Safe())return 4;Key(key,false);moving=true;
            while(gap>42&&timer.ElapsedMilliseconds<450) {
                Thread.Sleep(12);
                if(!Safe()||!Observe("Gap approach")||LastHealth<health)return 7;
                gap=FindGap(sign);landing=LandingDistance(sign,gap);
                Console.WriteLine("Measured edge="+gap+" landing="+landing);
                if(gap<0||landing<0){Console.WriteLine("Gap tracking uncertain; stopping.");return 8;}
            }
            if(gap<12||gap>48||landing<0||landing>180){Console.WriteLine("Takeoff distance not reliable; stopping.");return 8;}
            if(!Safe())return 4; TerrainAnchor=-1; Key(32,false);jumping=true;
            Console.WriteLine("Takeoff at measured edge="+gap+"; far platform="+landing);
            AirTargetSearch=true; Stopwatch flight=Stopwatch.StartNew();
            int peak=LastPlayer.y,priorY=peak,priorX=LastPlayer.x,flightProgress=0,landingFrames=0; bool landed=false;
            while(flight.ElapsedMilliseconds<1380){
                if(!Safe())return 4;
                                if(jumping&&flight.ElapsedMilliseconds>=740){Key(32,true);jumping=false;}
                if(striking&&flight.ElapsedMilliseconds-strikeAt>=80){Key(88,true);striking=false;}
                if(diving&&flight.ElapsedMilliseconds-strikeAt>=125){Key(83,true);diving=false;}
                Thread.Sleep(18);
                if(!Safe()||!Observe("Gap flight")||LastHealth<1){Console.WriteLine("Flight tracking lost or damage; stop.");return 7;}
                peak=Math.Min(peak,LastPlayer.y);
                Console.WriteLine("Flight t="+flight.ElapsedMilliseconds+"ms; y="+LastPlayer.y+" peak="+peak+" dy="+(LastPlayer.y-priorY));
                int rise=LastPlayer.y-priorY; int dxWorld=LastPlayer.x-priorX-(CameraVotes>=4?CameraDx:0);priorX=LastPlayer.x; if(Math.Abs(dxWorld)<50)flightProgress+=sign*dxWorld;
                if(EnemyX>=0){
                    int mx=EnemyX-tx-CameraDx,my=EnemyY-ty-CameraDy;
                    if(tx>=0&&Math.Abs(mx)<30&&Math.Abs(my)<28)targetFrames++;
                    else targetFrames=1;
                    tx=EnemyX;ty=EnemyY;
                }else{targetFrames=0;tx=ty=-1;}
                int ex=EnemyX-LastPlayer.x,ey=EnemyY-LastPlayer.y;
                // Strike while descending toward the first visible enemy, rather than waiting until collision.
                if(!striking&&!diving&&!pogoSent&&!groundStrike&&flight.ElapsedMilliseconds>=620&&rise>=-2&&targetFrames>=2&&sign*ex>=15&&sign*ex<=75&&ey>=19&&ey<=65){
                    if(!Safe())return 4;if(jumping){Key(32,true);jumping=false;}
                    Key(83,false);diving=true;Thread.Sleep(18);if(!Safe())return 4;Key(88,false);striking=true;strikeAt=flight.ElapsedMilliseconds;pogoSent=true;
                    Console.WriteLine("Early descending pogo toward tracked enemy at "+strikeAt+"ms, offset="+ex+","+ey);
                } else if(!striking&&!diving&&!groundStrike&&flight.ElapsedMilliseconds>=700&&rise>=-5&&targetFrames>=2&&sign*ex>=12&&sign*ex<=70&&Math.Abs(ey)<=38){
                    if(!Safe())return 4;Key(88,false);striking=true;strikeAt=flight.ElapsedMilliseconds;groundStrike=true;
                    Console.WriteLine("Pre-landing horizontal strike at "+strikeAt+"ms, offset="+ex+","+ey);
                }
                if(flight.ElapsedMilliseconds>=850&&GroundProfile[38]>=55&&GroundProfile[40]>=62&&GroundProfile[42]>=55&&Math.Abs(rise)<=6)landingFrames++;else landingFrames=0;
                if(landingFrames>=3){landed=true;Console.WriteLine("Stable floor confirmed beneath Hornet.");}
                priorY=LastPlayer.y;
                if(landed&&flight.ElapsedMilliseconds>=1000)break;
            }
            if(jumping){Key(32,true);jumping=false;}
            if(moving){Key(key,true);moving=false;}
            if(striking){Key(88,true);striking=false;} if(diving){Key(83,true);diving=false;}
            Thread.Sleep(85);
            if(Safe()&&Observe("Landing check")&&LastHealth>1&&(landed||(GroundProfile[38]>=55&&GroundProfile[40]>=62&&GroundProfile[42]>=55&&LastPlayer.y<250))){
                int count=LandingCombat(sign);
                Console.WriteLine("Integrated combat strikes="+count+"; estimated flight progress="+flightProgress);
            }
            AirTargetSearch=false; Thread.Sleep(160); bool settled=VerifyLanding(health); landed=settled; bool ok=settled&&LastHealth==health;
            Console.WriteLine("Settled without detected damage="+ok+"; stable floor="+landed+"; pogo sent="+pogoSent+"; landing attack="+groundStrike+"; verify platform visually.");
            return ok?0:7;
        } finally {
            AirTargetSearch=false; templateActive=false; if(striking)try{Key(88,true);}catch{} if(diving)try{Key(83,true);}catch{} if(jumping)try{Key(32,true);}catch{}
            if(moving)try{Key(key,true);}catch{}
        }
    } 
    static bool Heal(bool allowNear) {
        if(!Safe()||!Observe("Healing check")||LastPlayer==null)return false;
        int health=LastHealth,silk=LastSilk;
        if(health<1||health>=5||silk<85){Console.WriteLine("Bind skipped: health="+health+" silk="+silk+"%.");return false;}
        if(!allowNear&&EnemyX>=0&&Math.Abs(EnemyX-LastPlayer.x)<95){Console.WriteLine("Bind skipped: possible enemy too close.");return false;}
        if(!Safe())return false;
        Key(37,false);
        try{
            Stopwatch charge=Stopwatch.StartNew();
            while(charge.ElapsedMilliseconds<1250){if(!Safe())return false;Thread.Sleep(10);}
        }finally{Key(37,true);}
        Thread.Sleep(400);
        bool ok=Safe()&&Observe("Bind result")&&LastHealth>health&&LastSilk<silk;
        Console.WriteLine("Bind verified="+ok+"; health "+health+" -> "+LastHealth+"; silk "+silk+" -> "+LastSilk);
        return ok;
    } 

    static bool TrackPlatform(ref int x,ref int y) {
      if(priorGray==null)return false;
      int px=x+(CameraVotes>=4?CameraDx:0),py=y+(CameraVotes>=4?CameraDy:0),best=999,bx=-1,by=-1;
      for(int yy=Math.Max(13,py-48);yy<=Math.Min(VH-14,py+48);yy+=3)
       for(int xx=Math.Max(13,px-48);xx<=Math.Min(VW-14,px+48);xx+=3){
        int cost=TemplateCost(xx,yy)+(Math.Abs(xx-px)+Math.Abs(yy-py))/14;
        if(cost<best){best=cost;bx=xx;by=yy;}
       }
      if(bx<0||best>24)return false;
      int cx=bx,cy=by;
      for(int yy=Math.Max(13,cy-3);yy<=Math.Min(VH-14,cy+3);yy++)
       for(int xx=Math.Max(13,cx-3);xx<=Math.Min(VW-14,cx+3);xx++){
        int cost=TemplateCost(xx,yy)+(Math.Abs(xx-px)+Math.Abs(yy-py))/14;
        if(cost<best){best=cost;bx=xx;by=yy;}
       }
      if(best>20)return false;x=bx;y=by;return true;
    }
    static void SetHeld(List<uint> held,uint key,bool want){
      bool has=held.Contains(key);
      if(want&&!has){if(!Safe())throw new InvalidOperationException("Game focus lost");Key(key,false);held.Add(key);}
      else if(!want&&has){Key(key,true);held.Remove(key);}
    }
    sealed class InputResponseProbe {
        int px,py,hp=-1,dx,dy; bool baseline=false; long acceptedAt; uint key; int confirmed,unknown; double sum,max;
        public void Pressed(uint vk,long ticks){if(vk!=65&&vk!=68&&vk!=32)return;if(key!=0){unknown++;key=0;}if(!baseline||Math.Abs(dx)>2||Math.Abs(dy)>2)return;key=vk;acceptedAt=ticks;}
        public void Lost(){if(key!=0){unknown++;key=0;}baseline=false;}
        public void Frame(int x,int y,int health,bool camera,int camX,int camY,long ticks){if(!camera||health<1||(baseline&&hp!=health)){Lost();} if(!camera||health<1)return;
          if(baseline){dx=x-px-camX;dy=y-py-camY;
            if(key!=0){double ms=(ticks-acceptedAt)*1000.0/Stopwatch.Frequency;if(ms>300||Math.Abs(dx)>60||Math.Abs(dy)>60){unknown++;key=0;}
            else if((key==65&&dx<=-3)||(key==68&&dx>=3)||(key==32&&dy<=-3)){confirmed++;sum+=ms;max=Math.Max(max,ms);key=0;}}
          }else{dx=dy=0;}px=x;py=y;hp=health;baseline=true;}
        public void Report(){if(confirmed>0||unknown>0)Console.WriteLine("INPUT RESPONSE observed="+confirmed+" unresolved="+unknown+" mean_ms="+(confirmed==0?0:Math.Round(sum/confirmed,1))+" max_ms="+Math.Round(max,1)+" (visual correlation, not causal guarantee)");}
        public static int Test(){var q=new InputResponseProbe();long t=Stopwatch.GetTimestamp();long step=Stopwatch.Frequency/100; q.Frame(320,290,5,true,0,0,t);q.Pressed(68,t);q.Frame(324,290,5,true,0,0,t+step);if(q.confirmed!=1||q.unknown!=0)return 1;q.Frame(324,290,5,true,0,0,t+2*step);q.Pressed(32,t+2*step);q.Frame(324,286,3,true,0,0,t+3*step);if(q.confirmed!=1||q.unknown!=1)return 2;Console.WriteLine("PASS visual input response, camera and damage uncertainty censored");return 0;}
    }
    static void SetDirection(List<uint> held,int direction){if(direction>=0)SetHeld(held,65,false);if(direction<=0)SetHeld(held,68,false);if(direction!=0)SetHeld(held,direction<0?65u:68u,true);}
    static void ReleaseHeld(List<uint> held){for(int i=held.Count-1;i>=0;i--)try{Key(held[i],true);}catch{}held.Clear();}
    static int LivePlatform(int x,int top){
      if(x<16||x>=VW-16||top<15||top>=VH-30)return 2;
      if(!Safe()||!Observe("Live platform start")||LastHealth<=0||LastPlayer==null)return 6;
      int health=LastHealth, anchorY=top+13, dx0=x-LastPlayer.x, rise=LastPlayer.y+24-top;
      if(Math.Abs(dx0)>190||rise<0||rise>170){Console.WriteLine("Target beyond calibrated jump.");return 8;}
      if(!BeginEnemyTemplate(x,anchorY)){Console.WriteLine("Platform has insufficient visual texture.");return 8;}
      templateActive=false;int n=0,good=0,lost=0,settled=0,lastDy=rise;
      List<uint> keys=new List<uint>();Stopwatch clock=Stopwatch.StartNew();
      try{
        SetHeld(keys,32,true);
        bool delay=Math.Abs(dx0)<48&&rise>90;
        if(!delay)SetHeld(keys,(uint)(dx0>0?68:65),true);
        while(clock.ElapsedMilliseconds<1800&&Safe()){
          long now=clock.ElapsedMilliseconds;bool player=Observe("Realtime platform");n++;
          bool target=TrackPlatform(ref x,ref anchorY);
          if(!player||!target||LastHealth<health){lost++;if(lost>=3||LastHealth<health){Console.WriteLine("Stop: damage or tracking lost.");return 7;}Thread.Sleep(6);continue;}
          lost=0;good++;int dx=x-LastPlayer.x,dy=LastPlayer.y+24-(anchorY-13);
          if(now>=620)SetHeld(keys,32,false);
          int steer=(!delay||now>=260)?(dx>13?1:dx<-13?-1:0):0;
          if(now>1050&&Math.Abs(dx)<25)steer=0;
          SetHeld(keys,65,steer<0);SetHeld(keys,68,steer>0);
          if(now>550&&Math.Abs(dx)<30&&Math.Abs(dy)<16&&Math.Abs(lastDy-dy)<7)settled++;else settled=0;
          Console.WriteLine("Platform feedback dx="+dx+" footDelta="+dy+" steer="+steer+" t="+now+"ms");
          if(settled>=3){Console.WriteLine("Live landing visually confirmed; frames="+n+" tracked="+good+" elapsed="+clock.ElapsedMilliseconds+"ms.");return 0;}
          lastDy=dy;Thread.Sleep(5);
        }
        Console.WriteLine("Live platform timeout; frames="+n+" tracked="+good);return 8;
      }finally{ReleaseHeld(keys);templateActive=false;}
    }
    static int LiveFight(int seconds){
      if(seconds<1||seconds>25||!Safe())return 6; GenericEnemySearch=true; bool started=false; for(int retry=0;retry<10&&Safe();retry++){if(Observe("Realtime combat start")&&LastHealth>0){started=true;break;}Thread.Sleep(60);}if(!started)return 6;
      LocalTargetSearch=true;AirTargetSearch=true;
      List<uint> held=new List<uint>();TargetLock target=new TargetLock(),projectile=new TargetLock();Stopwatch timer=Stopwatch.StartNew();
      int n=0,locks=0,attacks=0,jumps=0,miss=0,facing=0,lastHealth=LastHealth,zero=0,avoid=0;
      long strikeUntil=0,jumpUntil=0,lastStrike=-1000,lastJump=-1000,avoidUntil=0;
      try{
       while(timer.ElapsedMilliseconds<seconds*1000&&Safe()){
        long now=timer.ElapsedMilliseconds;
        if(now>=strikeUntil){SetHeld(held,88,false);SetHeld(held,83,false);SetHeld(held,87,false);}
        if(now>=jumpUntil)SetHeld(held,32,false);
        bool found=Observe("Realtime fight");n++;
        if(LastHealth<=0){if(++zero>=4)return 7;}else zero=0;
        if(!found||LastPlayer==null){SetHeld(held,65,false);SetHeld(held,68,false);if(++miss>=11)return 7;continue;}
        miss=0;TrackTarget(target); if(MossFight){int oldX=projectile.X,oldY=projectile.Y;projectile.Push(ProjectileX,ProjectileY,CameraDx,CameraDy,CameraVotes>=4); if(oldX>=0&&projectile.Frames>=2&&projectile.Motion>=3){int dxp=projectile.X-LastPlayer.x,dyp=projectile.Y-LastPlayer.y, vx=projectile.X-oldX-CameraDx,vy=projectile.Y-oldY-CameraDy; if(Math.Abs(dxp)<105&&dyp>-105&&dyp<38&&Math.Abs(dxp+vx*6)<Math.Abs(dxp)&&vy>=-3){avoid=dxp<0?1:-1; if(dyp<-50&&Math.Abs(dxp)>38)avoid=-avoid; if(FindGap(avoid)<0||FindGap(avoid)>65){avoidUntil=now+245; Console.WriteLine("Moss projectile dodge "+dxp+","+dyp);}}}}
        if(LastHealth>0&&LastHealth<=2&&LastSilk>=85){ReleaseHeld(held);Heal(true);lastHealth=LastHealth;continue;}
        lastHealth=LastHealth;
        if(MossFight&&now<avoidUntil){SetHeld(held,65,avoid<0);SetHeld(held,68,avoid>0);Thread.Sleep(4);continue;} if(!target.Ready&&!(target.Frames>=2&&target.Motion>=4)&&!(MossFight&&target.Frames>=4&&target.X>=0)){SetHeld(held,65,false);SetHeld(held,68,false);Thread.Sleep(6);continue;}
        locks++;int dx=target.X-LastPlayer.x,dy=target.Y-LastPlayer.y,dir=dx<0?-1:1;
        if(!MossFight&&Math.Abs(dx)<30&&dy>=-15&&dy<=38&&now-lastJump>950&&FindGap(dir)<0){SetHeld(held,32,true);jumpUntil=now+450;lastJump=now;jumps++;}
        int steer=Math.Abs(dx)>64&&Math.Abs(dx)<(MossFight?195:110)&&Math.Abs(dy)<35&&(FindGap(dir)<0||FindGap(dir)>90)?dir:0;
        bool upward=dy>=-105&&dy<-28&&Math.Abs(dx)<=(MossFight?55:45); bool reachable=Math.Abs(dx)>=8&&Math.Abs(dx)<=70&&dy>=-48&&dy<=36;
        bool aerial=dy>=20&&dy<=72&&Math.Abs(dx)<65&&now<jumpUntil;
        if((reachable||aerial||upward)&&now-lastStrike>265){
          if(!upward&&!aerial&&facing!=dir){steer=dir;facing=dir;}
          SetHeld(held,83,aerial);SetHeld(held,87,!aerial&&upward);
          SetHeld(held,88,true);strikeUntil=now+75;lastStrike=now;attacks++;
          Console.WriteLine("Closed-loop strike "+attacks+" dx="+dx+" dy="+dy);
        }
        SetHeld(held,65,steer<0);SetHeld(held,68,steer>0);if(steer!=0)facing=steer;Thread.Sleep(6);
       }
       return 0;
      }finally{ReleaseHeld(held);LocalTargetSearch=false;AirTargetSearch=false;GenericEnemySearch=false;Console.WriteLine("REALTIME: "+n+" frames; "+Math.Round(1000.0*n/Math.Max(1,timer.ElapsedMilliseconds),1)+" fps; locks="+locks+" strikes="+attacks+" jumps="+jumps+" health="+LastHealth);}
    }

    // Goal-directed passage on a visually verified, continuous floor segment.
    // A single known gap, continuous foreground visual combat during the jump.
    static int BossFaceX=-1,BossFaceY=-1,BossFaceScore=0;
    static readonly BodyVision bodyVision=new BodyVision();
    static void CopyEye() {
        BossFaceX=bodyVision.BossFaceX; BossFaceY=bodyVision.BossFaceY;
        BossFaceScore=bodyVision.BossFaceScore;
    }
    static void FindBossFace(Found p){
        bodyVision.Eyes(rgbBuffer,p==null?-1:p.x,p==null?-1:p.y);
        CopyEye();
    }
    static BellShape DetectBell(Found player,BodyTrack track,long now,bool camera){
        var boxes=bodyVision.Scan(rgbBuffer,player.x,player.y);
        CopyEye();
        var chosen=track.Step(now,boxes,CameraDx,CameraDy,camera,plume.X);
        if(chosen==null || !chosen.Face){BossFaceX=BossFaceY=-1;BossFaceScore=0;}
        return chosen;
    }
    static readonly int[] ringX={100,87,50,0,-50,-87,-100,-87,-50,0,50,87},ringY={0,50,87,100,87,50,0,-50,-87,-100,-87,-50};
    static int Lum(int x,int y){if(x<0||x>=VW||y<0||y>=VH)return 0;int i=(y*VW+x)*3;return (rgbBuffer[i+2]*3+rgbBuffer[i+1]*6+rgbBuffer[i])/10;}
    static List<BellBall> FindBallsOriginal(Found pl){
      var outp=new List<BellBall>();int lo=pl==null?30:Math.Max(30,pl.x-250),hi=pl==null?610:Math.Min(610,pl.x+250);
      for(int y=40;y<=312;y+=5)for(int x=lo;x<=hi;x+=5){if(pl!=null&&Math.Abs(x-pl.x)<22&&Math.Abs(y-pl.y+13)<36)continue;
        int dark=0,outBright=0,inSum=0,outSum=0,edgeSum=0;for(int k=0;k<12;k++){int px=ringX[k],py=ringY[k];int inside=Lum(x+px*15/100,y+py*15/100);int edge=Lum(x+px*25/100,y+py*25/100);int outer=Lum(x+px*32/100,y+py*32/100);if(inside<110)dark++;if(outer>125)outBright++;inSum+=inside;outSum+=outer;edgeSum+=Math.Max(0,outer-edge);}
        double sc=(outSum-inSum)/12.0+edgeSum/24.0;if(dark<7||outBright<6||sc<42)continue;var c=new BellBall{X=x,Y=y,Score=sc};bool added=false;for(int j=0;j<outp.Count;j++)if(Math.Abs(outp[j].X-x)<30&&Math.Abs(outp[j].Y-y)<30){if(sc>outp[j].Score)outp[j]=c;added=true;break;}if(!added)outp.Add(c);
      }
      outp.Sort((a,b)=>b.Score.CompareTo(a.Score));if(outp.Count>12)outp.RemoveRange(12,outp.Count-12);return outp;
    }
static readonly int[] fastIn=MakeRingOffsets(15),fastEdge=MakeRingOffsets(25),fastOut=MakeRingOffsets(32);
static int[] MakeRingOffsets(int r){var a=new int[12];for(int k=0;k<12;k++)a[k]=((ringY[k]*r/100)*VW+ringX[k]*r/100)*3;return a;}
static int FastLum(int i){return (rgbBuffer[i+2]*3+rgbBuffer[i+1]*6+rgbBuffer[i])/10;}
static readonly byte[] ringLuma=new byte[VW*VH];
static readonly int[] lumIn=MakeLumOffsets(15),lumEdge=MakeLumOffsets(25),lumOut=MakeLumOffsets(32);
static int[] MakeLumOffsets(int r){var a=new int[12];for(int k=0;k<12;k++)a[k]=(ringY[k]*r/100)*VW+ringX[k]*r/100;return a;}
static int RingAt(byte[] a,int x,int y){return x>=0&&x<VW&&y>=0&&y<VH?a[y*VW+x]:0;}
static List<BellBall> FindBalls(Found pl,bool prepared=false){
 byte[] luma=prepared?bodyVision.PreparedLuma:ringLuma;
 if(!prepared)for(int i=0,j=0;i<luma.Length;i++,j+=3)luma[i]=(byte)((rgbBuffer[j+2]*3+rgbBuffer[j+1]*6+rgbBuffer[j])/10);
 var outp=new List<BellBall>();int lo=pl==null?30:Math.Max(30,pl.x-250),hi=pl==null?610:Math.Min(610,pl.x+250);
 for(int y=40;y<=312;y+=5)for(int x=lo;x<=hi;x+=5){if(pl!=null&&Math.Abs(x-pl.x)<22&&Math.Abs(y-pl.y+13)<36)continue;
  int dark=0,outBright=0,inSum=0,outSum=0,edgeSum=0,center=y*VW+x;bool safe=x>=32&&x<VW-32;
  for(int k=0;k<12;k++){int inside,edge,outer;if(safe){inside=luma[center+lumIn[k]];edge=luma[center+lumEdge[k]];outer=luma[center+lumOut[k]];}else{int px=ringX[k],py=ringY[k];inside=RingAt(luma,x+px*15/100,y+py*15/100);edge=RingAt(luma,x+px*25/100,y+py*25/100);outer=RingAt(luma,x+px*32/100,y+py*32/100);}
  if(inside<110)dark++;if(outer>125)outBright++;inSum+=inside;outSum+=outer;edgeSum+=Math.Max(0,outer-edge);}
  double sc=(outSum-inSum)/12.0+edgeSum/24.0;if(dark<7||outBright<6||sc<42)continue;var c=new BellBall{X=x,Y=y,Score=sc};bool added=false;for(int j=0;j<outp.Count;j++)if(Math.Abs(outp[j].X-x)<30&&Math.Abs(outp[j].Y-y)<30){if(sc>outp[j].Score)outp[j]=c;added=true;break;}if(!added)outp.Add(c);
 }
 outp.Sort((a,b)=>b.Score.CompareTo(a.Score));if(outp.Count>12)outp.RemoveRange(12,outp.Count-12);return outp;
}
static int FastRingTest(){double orig=0,fast=0;for(int k=0;k<6;k++){rgbBuffer=System.IO.File.ReadAllBytes(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"pose147-"+k+".bgr"));var a=FindBallsOriginal(null);var b=FindBalls(null);if(a.Count!=b.Count)return 1;for(int i=0;i<a.Count;i++)if(a[i].X!=b[i].X||a[i].Y!=b[i].Y||a[i].Score!=b[i].Score)return 2;bodyVision.Scan(rgbBuffer,-1,-1);var c=FindBalls(null,true);if(c.Count!=a.Count)return 3;for(int i=0;i<a.Count;i++)if(a[i].X!=c[i].X||a[i].Y!=c[i].Y||a[i].Score!=c[i].Score)return 4;
 var t=Stopwatch.StartNew();for(int i=0;i<10;i++)FindBallsOriginal(null);orig+=t.Elapsed.TotalMilliseconds;t.Restart();for(int i=0;i<10;i++)FindBalls(null,true);fast+=t.Elapsed.TotalMilliseconds;
 }Console.WriteLine("PASS exact ring candidates on six real raw frames; original="+(orig/60).ToString("F2")+"ms shared_luma="+(fast/60).ToString("F2")+"ms");return 0;}
static int RingBenchmark(string path){using(var src=new Bitmap(path))using(var im=new Bitmap(VW,VH,PixelFormat.Format24bppRgb)){using(var g=Graphics.FromImage(im))g.DrawImage(src,0,0,VW,VH);var p=Detect(im);var a=FindBallsOriginal(p);var b=FindBalls(p);if(a.Count!=b.Count)return 1;for(int i=0;i<a.Count;i++)if(a[i].X!=b[i].X||a[i].Y!=b[i].Y||a[i].Score!=b[i].Score)return 2;
 var sw=Stopwatch.StartNew();for(int i=0;i<40;i++)FindBallsOriginal(p);double old=sw.Elapsed.TotalMilliseconds/40;sw.Restart();for(int i=0;i<40;i++)FindBalls(p);Console.WriteLine("PASS exact candidate equivalence n="+a.Count+" original_ms="+old.ToString("F2")+" new_ms="+(sw.Elapsed.TotalMilliseconds/40).ToString("F2"));return 0;}}
    // RingMotion associates candidates before filtering or ranking hazards.
    static bool retreatSafe(BellShape boss, Found pl, double vx){return (boss.X>pl.x?boss.L-pl.x:pl.x-boss.R)>160&&((boss.X-pl.x)*vx>0)&&boss.B>275;}
    static readonly PlumeTracker plume=new PlumeTracker(); static byte[] dustBase=new byte[VW*VH*3]; static long dustSample=-10000;static int dustX=-1;static double dustScore;static long dustSeen=-10000;
    static int ceilingX=-1;static long ceilingSeen=-10000,ceilingSample=-10000;
    static int[] ceilingBase=new int[640];
    static void DetectCeilingWarning(Found p,long now){
       if(now-ceilingSample<120)return;
       int[] current=new int[640];int best=0,bx=-1;
       for(int x=35;x<606;x+=5){int score=0;for(int y=60;y<190;y+=5){int center=(Lum(x-3,y)+Lum(x,y)+Lum(x+3,y))/3,side=(Lum(x-17,y)+Lum(x+17,y))/2;if(center>135&&center-side>24)score+=center-side;}current[x]=score;}
       if(ceilingSample>=0&&Math.Abs(CameraDx)<4&&Math.Abs(CameraDy)<4){for(int x=40;x<601;x+=5){int s=current[x]-ceilingBase[x];if(s>best&&Math.Abs(x-p.x)<100){best=s;bx=x;}}if(best>750&&current[bx]>1100){ceilingX=bx;ceilingSeen=now;}}
       if(now-ceilingSeen>350)ceilingX=-1;ceilingBase=current;ceilingSample=now;
    }    static void DetectDust(Found p,long now){plume.Feed(rgbBuffer,now,p.x,p.y,CameraVotes>=4?CameraDx:0,CameraVotes>=4?CameraDy:0,CameraVotes>=4||CameraStill);dustX=plume.X;dustSeen=plume.Seen;dustScore=plume.Score;}

    static bool TrueToss(BellShape boss,List<BellBall> balls){if(boss==null||boss.N<5000||boss.B<270||boss.T>225||boss.B-boss.T<85||boss.R-boss.L>350)return false;foreach(var a in balls)foreach(var b in balls){if(a==b||a.Life<2||b.Life<2||Math.Abs(a.VY)+Math.Abs(a.VX)<70||Math.Abs(b.VY)+Math.Abs(b.VX)<70||a.Score<105||b.Score<105||a.Y<165||b.Y<165||a.Y>255||b.Y>255||a.X<boss.L-25||b.X<boss.L-25||a.X>boss.R+25||b.X>boss.R+25)continue;if(Math.Abs(a.Y-b.Y)<=25&&Math.Abs(a.X-b.X)>=45&&Math.Abs(a.X-b.X)<=160)return true;}return false;}
    // Collect the visible silk cocoon without a pause between approach and combat.
    static int FindCocoon(Found pl) {
      if(pl==null)return -1; int best=-1,bs=0;
      for(int x=82;x<620;x+=3){int count=0,rows=0;
        for(int y=190;y<281;y+=2){int row=0;for(int dx=-12;dx<=12;dx+=2){
          int p=(y*VW+x+dx)*3;int b=rgbBuffer[p],g=rgbBuffer[p+1],r=rgbBuffer[p+2];
          if(r>=235&&g>=218&&b>=190&&r-b<65)row++;
        }if(row>=3)rows++;count+=row;}
        if(rows>=20&&count>=150&&count>bs){bs=count;best=x;}
      }
      return best;
    }
    static int BenchmarkVision() {
        Quiet=true;
        for(int mode=0;mode<2;mode++){
            FastGuard=mode==1;captureTicks=detectTicks=0;measuredFrames=0;
            Stopwatch timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<3000&&Safe()){Observe("Benchmark");}
            Console.WriteLine("BENCH "+(FastGuard?"optimized guard":"original guard")+" frames="+measuredFrames+" fps="+Math.Round(measuredFrames*1000.0/Math.Max(1,timer.ElapsedMilliseconds),1)+" capture_ms="+Math.Round(captureTicks*1000.0/Stopwatch.Frequency/Math.Max(1,measuredFrames),2)+" detect_ms="+Math.Round(detectTicks*1000.0/Stopwatch.Frequency/Math.Max(1,measuredFrames),2));
        }
        return 0;
    }    static int BellStart(int seconds) {
      if(!Safe()||seconds<1||seconds>600)return 6;var held=new List<uint>();var t=Stopwatch.StartNew();long lastHit=-300,hitUntil=0;int missing=0,firstDir=99;
      try {
        while(t.ElapsedMilliseconds<4200&&Safe()) {
          long now=t.ElapsedMilliseconds;
          if(now>=hitUntil){SetHeld(held,88,false);SetHeld(held,87,false);}
          Observe("Cocoon approach");if(LastHealth==0){if(++missing>=6)return 7;}else missing=0;
          if(LastSilk>=85)break;
          var pl=LastPlayer;if(pl==null){SetHeld(held,65,false);SetHeld(held,68,false);continue;}
          int x=FindCocoon(pl);int dx=x<0?90:x-pl.x;if(x>=0&&firstDir==99)firstDir=dx<-45?-1:dx>45?1:0;
          int dir=dx>24?1:dx< -24?-1:0;
          if(x<0&&pl.x>515)dir=0;
          SetHeld(held,65,dir<0);SetHeld(held,68,dir>0);
          if(x>=0&&Math.Abs(dx)<=40&&now-lastHit>=220){SetHeld(held,87,true);SetHeld(held,88,true);hitUntil=now+70;lastHit=now;Console.WriteLine("COCOON strike at "+x+" p="+pl.x);}
          if(now%200<35)Console.WriteLine("COCOON x="+x+" p="+pl.x+" hp="+LastHealth+" silk="+LastSilk);
          Thread.Sleep(4);
        }
      } finally {ReleaseHeld(held);}
      if(!Safe())return 6;
      Console.WriteLine("COCOON END hp="+LastHealth+" silk="+LastSilk);if(LastSilk>=85&&firstDir==99&&Safe()){
        Observe("Verify full-silk opening");if(LastHealth==5&&LastPlayer!=null){bool arena=false;using(var r=new Bitmap(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"arena-reference.png")))arena=MatchGameReference(r,35,.55);if(!arena)arena=ArenaEntry146.Classify(captureBuffer)>=2;
          if(arena){var openingClock=Stopwatch.StartNew();var openingHeld=new List<uint>();try{SetHeld(openingHeld,68,true);while(openingClock.ElapsedMilliseconds<950&&Safe()){Observe("Full-silk opening advance");if(LastHealth!=5||LastPlayer==null)break;FindBossFace(LastPlayer);if(BossFaceX>=0&&BossFaceScore>=85)break;Thread.Sleep(25);}}finally{ReleaseHeld(openingHeld);}Console.WriteLine("ENTRY full-silk opening completed; no victory inferred");}
        }
      }if(LastSilk>=85&&firstDir<=0&&Safe()){var advance=new List<uint>();var timer=Stopwatch.StartNew();int targetMs=firstDir<0?2350:1200;try{SetHeld(advance,68,true);while(timer.ElapsedMilliseconds<targetMs&&Safe()){Observe("Opening advance");if(LastHealth<5)break;if(timer.ElapsedMilliseconds>300&&LastPlayer!=null){FindBossFace(LastPlayer);if(BossFaceX>=0&&BossFaceScore>=85)break;}Thread.Sleep(25);}}finally{ReleaseHeld(advance);}}
      return BellFight(seconds);
    }
    static readonly SpriteBoxes spriteBoxes=new SpriteBoxes();static SpriteBox livePlayerBox,liveBossBox;static int diagRenderBusy;static RangeObservation liveRange;static RiskObservation liveRisk; static ReflexCue liveReflex;static BellBall liveRingCandidate;static volatile bool hudEstimated;static volatile int overlayFps10, overlayHealth, overlaySilk; static volatile string overlayState="PREPARANDO"; static object diagLock=new object();static Bitmap diagFrame;static int diagSaveBusy;static long diagAt=-1000,diagSaveAt=-1000;
    static Bitmap specialistFrame;static long specialistAt;static readonly Font tileFont=new Font("Segoe UI",7,FontStyle.Bold);static readonly StringFormat tileClip=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};static readonly Font diagnosticFont=new Font("Segoe UI",7,FontStyle.Bold);
    struct VizRing{public int X,Y;public bool Confirmed;}
    static VizRing[] liveVisualRings=new VizRing[0];
    static VizRing[] VisualRings(List<BellBall> balls,BellShape boss,BellBall hazard){var a=new List<VizRing>();foreach(var r in balls){bool solid=r==hazard||(r.Life>=4&&r.Confidence>=.55&&r.Score>=90);bool inside=boss!=null&&r.X>=boss.L&&r.X<=boss.R&&r.Y>=boss.T&&r.Y<=boss.B;if(!solid&&(r.Score<98||inside))continue;if(inside&&r!=hazard)continue;a.Add(new VizRing{X=r.X,Y=r.Y,Confirmed=solid});if(a.Count>=12)break;}return a.ToArray();}
    static int PanelRingTest(){var hazard=new BellBall{X=100,Y=190,Score=110,Confidence=.9,Life=5};var list=new List<BellBall>{hazard,new BellBall{X=400,Y=240,Score=102,Confidence=.3,Life=1},new BellBall{X=275,Y=240,Score=110,Confidence=.2,Life=1},new BellBall{X=500,Y=250,Score=75,Confidence=.2,Life=1}};var a=VisualRings(list,new BellShape{L=230,R=320,T=200,B=300},hazard);if(a.Length!=2||!a[0].Confirmed||a[1].Confirmed||a[1].X!=400)return 1;Console.WriteLine("PASS multi-ring display, confirmed/estimated, candidates inside body and weak candidates excluded");return 0;}
    static void DrawVisualRings(Graphics g,VizRing[] rings,float scale){if(rings==null)return;using(var solid=new Pen(Color.Magenta,Math.Max(1,4*scale)))using(var dashed=new Pen(Color.Magenta,Math.Max(1,3*scale))){dashed.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;foreach(var r in rings)g.DrawEllipse(r.Confirmed?solid:dashed,(r.X-24)*scale,(r.Y-24)*scale,48*scale,48*scale);}}
    static void DrawBoxes(Graphics g,SpriteBox p,SpriteBox b){using(var bp=new Pen(b.Full?Color.Lime:Color.DarkOrange,4))using(var pp=new Pen(p.Full?Color.Red:Color.DarkOrange,4)){if(!b.Full)bp.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;if(!p.Full)pp.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;if(b.Valid)g.DrawRectangle(bp,b.L,b.T,b.Width,b.Height);if(p.Valid)g.DrawRectangle(pp,p.L,p.T,p.Width,p.Height);}}
    static void Tile(Graphics g,Bitmap frame,int column,int row,string title,string subtitle,Action<Graphics> draw){
      int x=column*160,y=row*110;g.FillRectangle(Brushes.Black,x,y,160,110);
      g.DrawImageUnscaled(frame,x,y+16);
      var state=g.Save();g.TranslateTransform(x,y+16);g.ScaleTransform(.25f,.25f);if(draw!=null)draw(g);g.Restore(state);
      g.DrawString(title,tileFont,Brushes.LightGreen,x+2,y+1);g.FillRectangle(Brushes.Black,x,y+93,160,17);g.DrawString(subtitle,tileFont,Brushes.White,new RectangleF(x+2,y+94,156,16),tileClip);
    }
    static Bitmap MakeSpecialistView(Bitmap frame,SpriteBox pb,SpriteBox eb,RangeObservation range,ReflexCue cue,int smoke,int ringX,int ringY,int px,int py,bool route,int hp,int silk,string advice,string nav,VizRing[] rings=null,bool exact=false,string bossText=""){
      var m=new Bitmap(320,220,PixelFormat.Format24bppRgb);
      using(var thumb=new Bitmap(160,90,PixelFormat.Format24bppRgb))using(var tg=Graphics.FromImage(thumb))using(var g=Graphics.FromImage(m)){
       tg.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.Low;tg.DrawImage(frame,0,0,160,90);
       g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.Low;g.Clear(Color.Black);
       Action<Graphics> common=gg=>{if(!route){DrawBoxes(gg,pb,eb);DrawVisualRings(gg,rings,1);}};
       string warn=route?"Sin amenaza verificada":cue.Text;
       Tile(g,thumb,0,0,"REFLEJOS / PELIGRO",warn,gg=>{common(gg);using(var pen=new Pen(Color.OrangeRed,4)){if(smoke>=0)gg.DrawRectangle(pen,Math.Max(0,smoke-45),130,90,170);if(cue.Valid&&cue.X>=0&&cue.Y>=0){pen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;gg.DrawEllipse(pen,cue.X-18,cue.Y-18,36,36);}}});
       Tile(g,thumb,1,0,"ATAQUE / DISTANCIA",range.Valid?(exact?"D ":"D~ ")+range.Distance+"px DX "+range.DX+" DY "+range.DY:bossText,gg=>{common(gg);using(var pen=new Pen(Color.Yellow,4)){if(!exact)pen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;if(range.Valid)gg.DrawLine(pen,range.OwnX,range.OwnY,range.NearX,range.NearY);}});
       Tile(g,thumb,0,1,"VIDA / SEDA","HP "+(hp<0?"?":hp.ToString())+" / 5  Seda "+(silk<0?"?":silk+"%"),gg=>{common(gg);gg.DrawImage(frame,new Rectangle(5,12,270,144),new Rectangle(24,13,130,70),GraphicsUnit.Pixel);});
       Tile(g,thumb,1,1,"NAVEGACION / MAPA",route?nav:"En combate; "+advice,common);
      }return m;
    }
    static volatile FpsOverlay activeOverlay;static volatile bool overlayStop;static bool continuousOverlay=false,overlayStarted=false;static Stopwatch routeClock=Stopwatch.StartNew();static long routePreviewAt=0,routeRateAt=0;static int routeFrames=0;
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr insertAfter,int x,int y,int cx,int cy,uint flags);
    static System.IO.MemoryMappedFiles.MemoryMappedFile geometryFile;static System.IO.MemoryMappedFiles.MemoryMappedViewAccessor geometryView;static long geometrySeq;
    static void WriteGeomBox(int at,SpriteBox q){geometryView.Write(at,q.Valid?1:0);geometryView.Write(at+4,q.Full?1:0);geometryView.Write(at+8,q.L);geometryView.Write(at+12,q.T);geometryView.Write(at+16,q.R);geometryView.Write(at+20,q.B);}
    static void ShareGeometry(long now,SpriteBox pb,SpriteBox eb,VizRing[] rings){try{if(geometryView==null){geometryFile=System.IO.MemoryMappedFiles.MemoryMappedFile.CreateOrOpen(@"Local\DotSilksongGeometry154",512);geometryView=geometryFile.CreateViewAccessor();}long seq=Interlocked.Add(ref geometrySeq,2);geometryView.Write(0,seq-1);geometryView.Write(8,DateTime.UtcNow.Ticks);geometryView.Write(16,now);WriteGeomBox(24,pb);WriteGeomBox(48,eb);int count=Math.Min(12,rings==null?0:rings.Length);geometryView.Write(72,count);for(int i=0;i<count;i++){geometryView.Write(80+i*12,rings[i].X);geometryView.Write(84+i*12,rings[i].Y);geometryView.Write(88+i*12,rings[i].Confirmed?1:0);}geometryView.Write(0,seq);}catch{}}
    static void PublishDiagnostic(long now,Found p,BellShape b,BellBall danger,string action){
      var shareP=action=="RUTA VISUAL"||p==null?new SpriteBox():livePlayerBox;var shareB=action=="RUTA VISUAL"?new SpriteBox():liveBossBox;ShareGeometry(now,shareP,shareB,action=="RUTA VISUAL"?new VizRing[0]:liveVisualRings);SharedVision151.Publish(rgbBuffer,now,action=="RUTA VISUAL");overlayState=action;if(now-diagAt<8||Interlocked.CompareExchange(ref diagRenderBusy,1,0)!=0)return;
      diagAt=now;overlayHealth=LastHealth;overlaySilk=LastSilk;overlayState=action;
      Bitmap frame;try{frame=(Bitmap)captureBuffer.Clone();}catch{Interlocked.Exchange(ref diagRenderBusy,0);return;}
      var pb=action=="RUTA VISUAL"||p==null?new SpriteBox():livePlayerBox;
      var displayBoss=b??bodyVision.PartialBox??occludedVisual;var eb=displayBoss==null?new SpriteBox():liveBossBox;if(occludedVisual!=null&&b==null)eb=new SpriteBox(occludedVisual.L,occludedVisual.T,occludedVisual.R,occludedVisual.B,true,false);if(!eb.Valid&&displayBoss!=null)eb=new SpriteBox(displayBoss.L,displayBoss.T,displayBoss.R,displayBoss.B,true,false);var range=liveRange;var risk=liveRisk; bool exact=pb.Full&&eb.Full&&range.Valid; var previewRange=range; if(!exact&&p!=null&&displayBoss!=null&&displayBoss.L<=displayBoss.R&&displayBoss.T<=displayBoss.B&&(displayBoss.N>=100||occludedVisual!=null)){previewRange=RangeObservation.Measure(p.x,p.y,new BellShape{L=eb.L,R=eb.R,T=eb.T,B=eb.B},true,0,0);}else if(!exact&&p!=null&&BossFaceX>=0&&BossFaceScore>=85){previewRange=RangeObservation.Measure(p.x,p.y,new BellShape{L=BossFaceX,R=BossFaceX,T=BossFaceY,B=BossFaceY},true,0,0);}else if(!exact){previewRange=new RangeObservation();}
      bool hpEstimated=hudEstimated;var cue=liveReflex;var rb=danger??liveRingCandidate;int ringPx=p==null?-1:p.x,ringPy=p==null?-1:p.y;int hp=LastHealth,silk=LastSilk,fps=overlayFps10,eyeX=BossFaceX,eyeY=BossFaceY,sm=dustX,ce=ceilingX;
      bool smoke=sm>=0&&now-dustSeen<350,ceil=ce>=0&&now-ceilingSeen<350;string burrowText=burrow.Text;int exitX=burrow.ExitX;
      int bx=rb==null?-1:rb.X,by=rb==null?-1:rb.Y;bool ringConfirmed=danger!=null;var visualRings=action=="RUTA VISUAL"?new VizRing[0]:liveVisualRings;
      bool save=now-diagSaveAt>=600;if(save)diagSaveAt=now;
      ThreadPool.QueueUserWorkItem(delegate{Bitmap im=null;try{
        im=new Bitmap(320,180,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(im)){
          g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.Low;g.DrawImage(frame,0,0,320,180); if(action!="RUTA VISUAL"&&risk.CornerPressure>0&&ringPx>=0){using(var pen=new Pen(Color.OrangeRed,1.5f))using(var tint=new SolidBrush(Color.FromArgb(65,255,76,16))){g.FillEllipse(tint,ringPx/2f-24,ringPy/2f-32,48,48);g.DrawEllipse(pen,ringPx/2f-24,ringPy/2f-32,48,48);g.DrawLine(pen,ringPx/2f,ringPy/2f-8,ringPx/2f-risk.CornerSide*38,ringPy/2f-8);}}
          using(var bossPen=new Pen(eb.Full?Color.Lime:Color.DarkOrange,1.5f))
          using(var playerPen=new Pen(pb.Full?Color.Red:Color.DarkOrange,1.5f))
          using(var smokePen=new Pen(Color.Orange,1.5f))using(var ballPen=new Pen(Color.Magenta,1.5f))using(var eyePen=new Pen(Color.Cyan,1.5f)){
            if(pb.Valid)g.DrawRectangle(playerPen,pb.L/2f,pb.T/2f,pb.Width/2f,pb.Height/2f);
            if(!eb.Full)bossPen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;if(eb.Valid)g.DrawRectangle(bossPen,eb.L/2f,eb.T/2f,eb.Width/2f,eb.Height/2f);
            if(previewRange.Valid){using(var pen=new Pen(exact?Color.Yellow:Color.Gold,1.5f)){if(!exact)pen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;g.DrawLine(pen,previewRange.OwnX/2f,previewRange.OwnY/2f,previewRange.NearX/2f,previewRange.NearY/2f);if(previewRange.Distance==0)g.DrawEllipse(pen,previewRange.OwnX/2f-3,previewRange.OwnY/2f-3,6,6);}}
            if(eyeX>=0&&eb.Valid)g.DrawEllipse(eyePen,eyeX/2f-4,eyeY/2f-4,8,8);
            if(smoke)g.DrawRectangle(smokePen,Math.Max(0,(sm-42)/2f),110,42,47);
            DrawVisualRings(g,visualRings,.5f);if(bx>=0&&ringPx>=0){if(!ringConfirmed)ballPen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;g.DrawLine(ballPen,ringPx/2f,ringPy/2f,bx/2f,by/2f);}
            if(ceil)g.DrawLine(ballPen,ce/2f,12,ce/2f,145);if(exitX>=0){g.DrawEllipse(smokePen,exitX/2f-18,132,36,25);g.DrawLine(smokePen,exitX/2f,132,exitX/2f,160);}
          }
          {var font=diagnosticFont;
            g.FillRectangle(Brushes.Black,0,0,320,action=="RUTA VISUAL"?26:73);
            g.DrawString(action+" | HP "+(hpEstimated?"~":"")+hp+" | Seda "+(hpEstimated?"~":"")+silk+"% | "+(fps/10.0).ToString("F0")+" FPS",font,Brushes.White,2,0);
            if(action=="RUTA VISUAL")g.DrawString(NavigationCoachV142.Text,font,Brushes.LightGreen,2,13); if(action!="RUTA VISUAL"){
              g.DrawString(exact?range.Text:previewRange.Valid?"ESTIMADA DX "+previewRange.DX+" DY "+previewRange.DY+" D~"+previewRange.Distance+"px":burrowText,font,Brushes.Yellow,2,13);
              g.DrawString(AdaptiveDodge.ForecastText(range),font,Brushes.Cyan,2,25);
              g.DrawString(cue.Text,font,Brushes.Orange,2,37);g.DrawString(risk.Text,font,Brushes.Orange,2,49);g.DrawString(SpecialistCoachV141.Text,font,Brushes.LightGreen,2,61);
            }
          }
        }
        if(save&&Interlocked.CompareExchange(ref diagSaveBusy,1,0)==0){Bitmap copy=(Bitmap)im.Clone();ThreadPool.QueueUserWorkItem(delegate{try{copy.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"live-diagnostic.jpg"),ImageFormat.Jpeg);}catch{}finally{copy.Dispose();Interlocked.Exchange(ref diagSaveBusy,0);}});}
        long mosaicNow=Stopwatch.GetTimestamp(); Bitmap mosaic=null; if(mosaicNow>=specialistAt){long interval=Stopwatch.Frequency/60;specialistAt=specialistAt==0||mosaicNow-specialistAt>interval*2?mosaicNow+interval:specialistAt+interval;mosaic=MakeSpecialistView(frame,pb,eb,previewRange,cue,smoke?sm:-1,bx,by,ringPx,ringPy,action=="RUTA VISUAL",hp,silk,SpecialistCoachV141.Text,NavigationCoachV142.Text,visualRings,exact,burrowText);} lock(diagLock){if(diagFrame!=null)diagFrame.Dispose();diagFrame=im;im=null;if(mosaic!=null){if(specialistFrame!=null)specialistFrame.Dispose();specialistFrame=mosaic;}}var panel=activeOverlay;if(panel!=null)panel.QueueFrame();
      }catch(Exception e){Console.WriteLine("DIAG "+e.Message);}finally{frame.Dispose();if(im!=null)im.Dispose();Interlocked.Exchange(ref diagRenderBusy,0);}});
    }    sealed class FpsOverlay : System.Windows.Forms.Form {
        readonly IntPtr game; System.Windows.Forms.Label text,detail; System.Windows.Forms.PictureBox preview,specialistPreview; System.Windows.Forms.Timer timer; Stopwatch displayClock=Stopwatch.StartNew(),uiClock=Stopwatch.StartNew();long positionAt=-1000,labelAt=-1000;int displayed=0,queued=0,received=0,painted=0,miniReceived=0,miniPainted=0,miniDisplayed=0;double displayRate=0,miniRate=0;
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override System.Windows.Forms.CreateParams CreateParams {get{
            var cp=base.CreateParams;cp.ExStyle|=0x08000000|0x00000020|0x00000080;return cp;
        }}
        public FpsOverlay(IntPtr target) {
            game=target;FormBorderStyle=System.Windows.Forms.FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;
            StartPosition=System.Windows.Forms.FormStartPosition.Manual;Width=300;Height=458;BackColor=Color.FromArgb(18,22,24);Opacity=1.0; Text="Silksong Vision Diagnostico";
            text=new System.Windows.Forms.Label();text.Dock=System.Windows.Forms.DockStyle.Top;text.Height=43;text.TextAlign=ContentAlignment.MiddleCenter;
            text.Font=new Font("Segoe UI",13,FontStyle.Bold);text.ForeColor=Color.FromArgb(110,255,175);text.Text="VISION IA: midiendo";detail=new System.Windows.Forms.Label();detail.Dock=System.Windows.Forms.DockStyle.Bottom;detail.Height=42;detail.Font=new Font("Segoe UI",10);detail.ForeColor=Color.White;detail.TextAlign=ContentAlignment.MiddleCenter;detail.Text="Esperando datos";preview=new System.Windows.Forms.PictureBox();preview.Dock=System.Windows.Forms.DockStyle.Fill;preview.SizeMode=System.Windows.Forms.PictureBoxSizeMode.Zoom;specialistPreview=new System.Windows.Forms.PictureBox();specialistPreview.Dock=System.Windows.Forms.DockStyle.Bottom;specialistPreview.Height=210;specialistPreview.SizeMode=System.Windows.Forms.PictureBoxSizeMode.Zoom;Controls.Add(preview);Controls.Add(specialistPreview);Controls.Add(detail);Controls.Add(text);
            preview.Paint+=delegate{if(received!=painted){painted=received;displayed++;}};specialistPreview.Paint+=delegate{if(miniReceived!=miniPainted){miniPainted=miniReceived;miniDisplayed++;}};PositionOverlay(); timer=new System.Windows.Forms.Timer();timer.Interval=12;timer.Tick+=delegate{
                if(overlayStop){Close();return;} if(GetForegroundWindow()!=game){text.Text="VISION IA: PAUSA";return;}
                long t=uiClock.ElapsedMilliseconds;if(t-positionAt>=400){positionAt=t;PositionOverlay();if(!Visible)Show();SetWindowPos(Handle,new IntPtr(-1),Left,Top,Width,Height,0x0010|0x0040);}if(displayClock.ElapsedMilliseconds>=1000){displayRate=displayed*1000.0/Math.Max(1,displayClock.ElapsedMilliseconds);miniRate=miniDisplayed*1000.0/Math.Max(1,displayClock.ElapsedMilliseconds);Console.WriteLine("VIEW FPS "+displayRate.ToString("F1"));Console.WriteLine("SPECIALIST VIEW FPS "+miniRate.ToString("F1"));displayed=0;miniDisplayed=0;displayClock.Restart();}if(t-labelAt>=200){labelAt=t;text.Text="IA "+(overlayFps10/10.0).ToString("F0")+" | Vista "+displayRate.ToString("F0")+" | Mini "+miniRate.ToString("F0")+" FPS";detail.Text=overlayState+"   HP "+(hudEstimated?"~":"")+overlayHealth+"/5  Seda "+overlaySilk+"%"+Environment.NewLine+"Verde: Bestia | Rojo: Hornet | Naranja: riesgo | Rosa: campana";}SwapFrame();
            };timer.Start();
        }
        void PositionOverlay(){RECT rc;POINT p=new POINT();if(GetClientRect(game,out rc)&&ClientToScreen(game,ref p)){var area=System.Windows.Forms.Screen.FromHandle(game).WorkingArea;int right=p.x+rc.right+12;int left=p.x-Width-12;int x=left>=area.Left?left:right+Width<=area.Right?right:area.Right-Width-8;Location=new Point(x,Math.Max(area.Top+12,p.y+12));}}
        public void QueueFrame(){if(IsDisposed||!IsHandleCreated||Interlocked.CompareExchange(ref queued,1,0)!=0)return;try{BeginInvoke((Action)delegate{try{if(!IsDisposed&&GetForegroundWindow()==game)SwapFrame();}finally{Interlocked.Exchange(ref queued,0);}});}catch{Interlocked.Exchange(ref queued,0);}} void SwapFrame(){lock(diagLock){if(diagFrame!=null){var old=preview.Image;preview.Image=diagFrame;diagFrame=null;received++;preview.Invalidate();if(old!=null)old.Dispose();}if(specialistFrame!=null){var m=specialistPreview.Image;specialistPreview.Image=specialistFrame;specialistFrame=null;miniReceived++;specialistPreview.Invalidate();if(m!=null)m.Dispose();}}} protected override void OnFormClosed(System.Windows.Forms.FormClosedEventArgs e){activeOverlay=null;timer.Stop();timer.Dispose();if(preview.Image!=null)preview.Image.Dispose();if(specialistPreview.Image!=null)specialistPreview.Image.Dispose();base.OnFormClosed(e);}
    }
    static void StartOverlay() { if(continuousOverlay&&overlayStarted)return;overlayStarted=true;
        IntPtr g=IntPtr.Zero;if(IsGameFocused())g=GetForegroundWindow();else {var games=Process.GetProcessesByName("Hollow Knight Silksong");if(games.Length==1)g=games[0].MainWindowHandle;}if(g==IntPtr.Zero)return;overlayStop=false;overlayFps10=0;
        Thread t=new Thread(delegate(){try{var f=new FpsOverlay(g);activeOverlay=f;System.Windows.Forms.Application.Run(f);}catch(Exception e){Console.WriteLine("Overlay: "+e.Message);}});t.IsBackground=true;t.SetApartmentState(ApartmentState.STA);t.Start();
    }    static int OverlayTest(int seconds) {
      if(seconds<1||seconds>300)return 6;
      StartOverlay();Quiet=true;Stopwatch t=Stopwatch.StartNew();long window=0;int frames=0;
      try{while(t.ElapsedMilliseconds<seconds*1000){if(!Safe()){overlayFps10=0;frames=0;window=t.ElapsedMilliseconds;Thread.Sleep(100);continue;}Observe("Overlay test");frames++;long now=t.ElapsedMilliseconds;if(now-window>=1000){overlayFps10=(int)Math.Round(frames*10000.0/Math.Max(1,now-window));Console.WriteLine("VISION FPS "+(overlayFps10/10.0).ToString("F1"));frames=0;window=now;}}}finally{overlayStop=true;Quiet=false;}return 0;
    }
    // BellFight builds feasible actions. AdaptiveDodge selects one before execution.
    static int BellFight(int seconds) {
      if(seconds<1||seconds>600||!Safe())return 6;
      Quiet=true;StartOverlay();var held=new List<uint>();var sw=Stopwatch.StartNew();inputProbe=new InputResponseProbe();long acceptedBefore=keyAccepted;SpecialistCoachV141.NewFight();
      long lastJump=-2000,jumpEnd=0,lastHit=-1000,hitEnd=0,healEnd=0,lastSeen=-10000,lastDanger=-10000,lastSmoke=-10000,smokeUntil=0,ballUntil=0,overlayWindow=0,traceAt=-400,report=0,lastToss=-10000,healStart=-10000,lastHealAttempt=-10000,turnUntil=0;long landingUntil=-1000;int landingL=0,landingR=0,landingDir=0;
      long decisionLatencySum=0,decisionLatencyReport=0,decisionLatencyMax=0,profileCap=0,profileDetect=0,profileFrames=0,bodyTicks=0,ringTicks=0,bodyCount=0,ringCount=0;int decisionLatencyCount=0,rememberedHp=-1,rememberedSilk=-1;hudEstimated=false;int frames=0,attacks=0,jumps=0,heals=0,zero=0,miss=0,overlayCount=0,smokeDir=0,ballDir=0,lastDir=1,healSilk=0;
      var track=new BodyTrack(); BellShape lastRealBox=null;long lastRealBoxAt=-10000; double lastRealVX=0,lastRealVY=0; occludedVisual=null;burrow.Reset();
      var needle=new NeedleOptions();
      var gate=new AttackGate(1);
      var learner=new AdaptiveDodge(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dodge-learning.csv"));
      var windows=new GoWindows();
      Pick smokePick=new Pick(), landingPick=new Pick(), fallPick=new Pick(),castChoice=new Pick(),returnChoice=new Pick();
      bool smokeIssued=false, landingIssued=false, fallIssued=false,castPending=false;
      long lastClearRetreat=-10000,lastAirRetreat=-10000,castEnd=0,lastCast=-10000,castCandidate=-1;
      int casts=0,castSilk=0,castFace=0,castContext=-1,observedPlume=-1;
      bool observedTall=false,returnIssued=false,returnChosen=false,seenRealBoss=false;
      long observedPlumeAt=-10000;
      plume.Reset();ceilingX=-1;ceilingSeen=ceilingSample=-10000;
      List<BellBall> oldBalls=new List<BellBall>();
      long oldBallTime=0,lastBallScan=-1000;
      BellBall recentHazard=null;
      int scanDx=0,scanDy=0;bool scanReliable=true;
      long sidestepUntil=-1, lastValidFrame=-10000,lastCombatCue=-10000; int sidestep=0,lastCueHealth=5;
      int retreatConfidence=0;
      string trace=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"bell-trace-"+DateTime.Now.ToString("HHmmss"));System.IO.Directory.CreateDirectory(trace);
      string evidenceDir=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"attack-evidence-"+learner.Session);
      System.IO.Directory.CreateDirectory(evidenceDir);
      int traceBusy=0,evidenceBusy=0,evidenceCount=0,evidenceDropped=0,evidenceIndex=0; long lastAttackJump=-10000;
      long evidenceStart=-1;string evidenceId=null;
      int[] evidenceOffsets={0,25,50,75,100,125,150,200,230}; int[] spearOffsets={0,50,100,150,200,250,300,350,400,450,500,600,700,800,900}; int spearEvidenceIndex=0; long spearEvidenceStart=-1; string spearEvidenceId=null;
      Action<string,long,int,int> captureEvidence=(id,offset,hp,silk)=>{
          if(hudEstimated||evidenceCount>=1000||!Safe()){evidenceDropped++;return;}
          if(Interlocked.Increment(ref evidenceBusy)>4){Interlocked.Decrement(ref evidenceBusy);evidenceDropped++;return;}
          Bitmap frameCopy=null;
          try{frameCopy=(Bitmap)captureBuffer.Clone();}catch{Interlocked.Decrement(ref evidenceBusy);evidenceDropped++;return;}
          evidenceCount++;
          string path=System.IO.Path.Combine(evidenceDir,id+"-"+offset.ToString("D4")+"-h"+hp+"-s"+silk+".jpg");
          ThreadPool.QueueUserWorkItem(delegate{try{frameCopy.Save(path,ImageFormat.Jpeg);}catch(System.IO.IOException){}finally{frameCopy.Dispose();Interlocked.Decrement(ref evidenceBusy);}});
      };
      try {
        while(sw.ElapsedMilliseconds<seconds*1000&&Safe()){
          long now=sw.ElapsedMilliseconds;
          if(now>=jumpEnd)SetHeld(held,32,false);if(now>=castEnd)SetHeld(held,70,false);
          if(now>=hitEnd){SetHeld(held,88,false);SetHeld(held,87,false);SetHeld(held,83,false);}
          if(now>=healEnd)SetHeld(held,37,false);
          long beforeFrame=measuredFrames;
          bool located=Observe("Bell frame");
          bool fresh=measuredFrames>beforeFrame;
          frames++;overlayCount++;
          if(!Safe()){learner.Lost();return 4;}
          hudEstimated=false;if(fresh&&LastHealth>0)rememberedHp=LastHealth;if(fresh&&LastSilk>=0)rememberedSilk=LastSilk;if(fresh&&(LastHealth<0||LastSilk<0)&&located&&LastPlayer!=null&&rememberedHp>0&&rememberedSilk>=0){hudEstimated=true;if(LastHealth<0)LastHealth=rememberedHp;if(LastSilk<0)LastSilk=rememberedSilk;learner.TransientVisionGap(now,true);learner.ResourceObserve(now,-1,-1);castPending=false;}if(!fresh || sw.ElapsedMilliseconds-now>80 || LastHealth<0 || LastHealth>5 || LastSilk<0 || LastSilk>100) {if(inputProbe!=null)inputProbe.Lost();
              ReleaseHeld(held);learner.TransientVisionGap(now,located);track.Reset();plume.Reset();
              lastClearRetreat=lastAirRetreat=-10000;scanReliable=false;recentHazard=null;
              zero=0;castCandidate=-1;
              if(++miss>=150){Console.WriteLine("BELL STOP HUD/vision unknown, no death presumed");return 8;}
              continue;
          }
          if(!hudEstimated)learner.ResourceObserve(now,LastHealth,LastSilk); if(castPending && now-lastCast>=110 && LastSilk<=castSilk-30) {
              castPending=false; Console.WriteLine("BELL SPEAR SILK SPENT; impact unconfirmed");
          } else if(castPending && now-lastCast>900) {
              castPending=false; Console.WriteLine("BELL SPEAR consumption unconfirmed");
          }
          if(now-overlayWindow>=1000){overlayFps10=(int)Math.Round(overlayCount*10000.0/Math.Max(1,now-overlayWindow));Console.WriteLine("VISION FPS "+(overlayFps10/10.0).ToString("F1"));overlayCount=0;overlayWindow=now;}
          if(evidenceId!=null&&fresh&&evidenceIndex<evidenceOffsets.Length&&now>=evidenceStart+evidenceOffsets[evidenceIndex]){
              while(evidenceIndex+1<evidenceOffsets.Length&&now>=evidenceStart+evidenceOffsets[evidenceIndex+1]){evidenceIndex++;evidenceDropped++;}
              captureEvidence(evidenceId,now-evidenceStart,LastHealth,LastSilk);evidenceIndex++;
              if(evidenceIndex>=evidenceOffsets.Length)evidenceId=null;
          }
          if(spearEvidenceId!=null&&fresh&&spearEvidenceIndex<spearOffsets.Length&&now>=spearEvidenceStart+spearOffsets[spearEvidenceIndex]){
              while(spearEvidenceIndex+1<spearOffsets.Length&&now>=spearEvidenceStart+spearOffsets[spearEvidenceIndex+1]){spearEvidenceIndex++;evidenceDropped++;}
              captureEvidence(spearEvidenceId,now-spearEvidenceStart,LastHealth,LastSilk);spearEvidenceIndex++;
              if(spearEvidenceIndex>=spearOffsets.Length)spearEvidenceId=null;
          }
          Found p=LastPlayer;
          if(inputProbe!=null){if(p==null||!located||hudEstimated||!fresh)inputProbe.Lost();else inputProbe.Frame(p.x,p.y,LastHealth,CameraVotes>=4||CameraStill,CameraVotes>=4?CameraDx:0,CameraVotes>=4?CameraDy:0,Stopwatch.GetTimestamp());}
          if(LastHealth==0 || !located || p==null) {
              ReleaseHeld(held);track.Reset();plume.Reset();recentHazard=null;scanReliable=false;
              lastClearRetreat=lastAirRetreat=-10000;castCandidate=-1;
              if(fresh&&LastHealth>0&&!hudEstimated)learner.ObserveHudOnly(now,LastHealth,LastSilk);
              else learner.TransientVisionGap(now,false);
              if(LastHealth==0) {
                  zero++;
                  if(zero>=40 && p==null){learner.ZeroRun(true);return 7;}
                  if(zero>=110){Console.WriteLine("BELL STOP HUD unreadable");return 8;}
              } else {zero=0;if(++miss>=150){Console.WriteLine("BELL STOP HUD/vision unknown, no death presumed");return 8;}}
              continue;
          }
          if(now-lastValidFrame>100 && lastValidFrame>=0) {
              track.Reset();plume.Reset();recentHazard=null;scanReliable=false;
              lastClearRetreat=lastAirRetreat=-10000;castCandidate=-1;observedPlume=-1;
              windows=new GoWindows();needle=new NeedleOptions();sidestepUntil=-1;
          }
          lastValidFrame=now;miss=zero=0;
          bool camera=CameraVotes>=4 || CameraStill;
          DetectDust(p,now);DetectCeilingWarning(p,now);
          if(camera && observedPlume>=0)observedPlume+=CameraDx;
          if(plume.X>=0 && plume.Seen>observedPlumeAt) {
              observedPlume=plume.X; observedTall=plume.Tall; observedPlumeAt=plume.Seen;
              returnIssued=returnChosen=false;
          }
          if(!camera || now-observedPlumeAt>1700 || observedPlume<0 || observedPlume>639)observedPlume=-1;
          long bodyStart=Stopwatch.GetTimestamp();BellShape b=DetectBell(p,track,now,camera);bodyTicks+=Stopwatch.GetTimestamp()-bodyStart;bodyCount++;
          double vx=track.VX,vy=track.VY;
          if(b!=null && track.Reliable){seenRealBoss=true; lastSeen=now; if(!b.Partial){lastRealBox=new BellShape{L=b.L,R=b.R,T=b.T,B=b.B,N=b.N,Face=b.Face};lastRealBoxAt=now;lastRealVX=vx;lastRealVY=vy;}}
          if(!camera || (track.Seen && !track.Reliable))lastClearRetreat=lastAirRetreat=-10000;
          scanDx+=CameraDx;scanDy+=CameraDy;scanReliable&=camera;
          List<BellBall> balls=oldBalls; BellBall hazard=recentHazard;
          if(now-lastBallScan>=12) {
              long ringStart=Stopwatch.GetTimestamp();balls=FindBalls(p,true);ringTicks+=Stopwatch.GetTimestamp()-ringStart;ringCount++;
              hazard=RingMotion.Danger(balls,oldBalls,p.x,p.y,(now-oldBallTime)*.001,scanDx,scanDy,scanReliable,b);
              oldBalls=balls;oldBallTime=lastBallScan=now;recentHazard=hazard;
              scanDx=scanDy=0;scanReliable=true;
          }
          occludedVisual=b==null?Occlusion144.Predict(lastRealBox,now-lastRealBoxAt,lastRealVX,lastRealVY,camera,balls):null;burrow.Observe(now,b,track.Reliable,occludedVisual!=null,camera,vy,plume.X,plume.Score,plume.Seen); if(hazard!=null && b!=null && hazard.X>=b.L-10 && hazard.X<=b.R+10 &&
             hazard.Y>=b.T-10 && hazard.Y<=b.B+10)hazard=null;
          liveVisualRings=VisualRings(balls,b,hazard);liveRingCandidate=null;double ringCandidateScore=0;foreach(var cand in balls){if(cand.Score<98||(b!=null&&cand.X>=b.L&&cand.X<=b.R&&cand.Y>=b.T&&cand.Y<=b.B))continue;double priority=cand.Score/(1+Math.Abs(cand.X-p.x)/110.0+Math.Abs(cand.Y-p.y)/140.0);if(priority>ringCandidateScore){ringCandidateScore=priority;liveRingCandidate=cand;}}liveReflex=new ReflexCue();if(b!=null){var rc=ReflexCue.Make(1,b.X,b.Y,p.x,p.y,vx,vy,Math.Max(25,(b.R-b.L)/2),track.Confidence);var currentRange=RangeObservation.Measure(p.x,p.y,b,track.Reliable&&camera,vx,vy);if(rc.Confirmed&&currentRange.Valid){rc.D=currentRange.Distance;rc.ETA=currentRange.ETA;}liveReflex=ReflexCue.Choose(liveReflex,rc);}var ring=hazard??liveRingCandidate;if(ring!=null)liveReflex=ReflexCue.Choose(liveReflex,ReflexCue.Make(2,ring.X,ring.Y,p.x,p.y,ring.VX,ring.VY,40,hazard!=null?ring.Confidence:.35));if(plume.X>=0&&now-plume.Seen<350)liveReflex=ReflexCue.Choose(liveReflex,ReflexCue.Make(3,plume.X,282,p.x,p.y,0,0,35,plume.Score>=350?.72:.3));if(ceilingX>=0&&now-ceilingSeen<250)liveReflex=ReflexCue.Choose(liveReflex,ReflexCue.Make(4,ceilingX,140,p.x,p.y,0,0,25,.65));if(hazard!=null)lastDanger=now;if(ceilingX>=0&&Math.Abs(ceilingX-p.x)<66&&now-ceilingSeen<250)lastDanger=now;if(now-lastToss>1600&&TrueToss(b,balls))lastToss=now;
          if(now-traceAt>=400){traceAt=now;if(Interlocked.CompareExchange(ref traceBusy,1,0)==0){var snap=(Bitmap)captureBuffer.Clone();string fname=System.IO.Path.Combine(trace,now.ToString("D6")+"-h"+LastHealth+"-s"+LastSilk+"-p"+p.x+"_"+p.y+".jpg");ThreadPool.QueueUserWorkItem(delegate{try{snap.Save(fname,ImageFormat.Jpeg);}catch{}finally{snap.Dispose();Interlocked.Exchange(ref traceBusy,0);}});}}
          if((b!=null&&track.Reliable)||hazard!=null||(plume.X>=0&&plume.Score>=350)||ceilingX>=0&&now-ceilingSeen<260||LastHealth<lastCueHealth)lastCombatCue=now;lastCueHealth=LastHealth;if(!seenRealBoss&&now>12000&&now-lastCombatCue>10000&&LastHealth>0){Console.WriteLine("BELL ENTRY NO BOSS OR THREAT VERIFIED - recover route");return 8;}if(seenRealBoss&&now-lastSeen>10000&&now-lastCombatCue>10000&&LastHealth>0){Console.WriteLine("BELL NO BOSS OR RECENT COMBAT CUE - verify outcome");return 0;}
          int confidence=(int)Math.Round(100*track.Confidence);if(b==null||b.Partial||!track.Reliable)confidence=Math.Min(confidence,60);
          if(now-report>=300) {
              report=now;
              Console.WriteLine("BELL "+now+(hudEstimated?" hp_est=":" hp=")+LastHealth+" silk="+LastSilk+" p="+p.x+","+p.y+
                  " shape="+(b==null?"none":b.ToString())+" eye="+BossFaceX+","+BossFaceY+
                  " v="+Math.Round(vx)+","+Math.Round(vy)+" rel="+(b==null?"NA":(b.X-p.x)+","+(b.Y-p.y))+
                  " dir="+track.Direction+" confidence="+confidence+
                  " reliable="+track.Reliable+" age="+track.Age+" dust="+plume.X+
                  " ring="+(hazard==null?"none":hazard.ToString()+" q="+Math.Round(100*hazard.Confidence))+" phase="+burrow.State+" emerge="+burrow.ExitX);
          }
          int steer=0,jumpMs=0;
          bool ground=p.y>263,wantHeal=LastHealth<=4&&LastSilk>=82;
          bool airborne=b!=null&&b.B<253&&b.T<208;bool charging=b!=null&&b.B>=267&&b.R-b.L>=110&&(b.T>=210||(BossFaceY>=250&&Math.Abs(vx)>110));
          int side=b==null?0:b.X>=p.x?1:-1,dist=b==null?999:side>0?b.L-p.x:p.x-b.R;
          bool overlap=b!=null&&p.x>=b.L-12&&p.x<=b.R+12;
          bool approach=b!=null&&vx*side<-65,retreat=b!=null&&vx*side>65;
          bool falling=airborne&&vy>90; livePlayerBox=spriteBoxes.Player(rgbBuffer,p.x,p.y,p.L,p.T,p.R,p.B);liveBossBox=spriteBoxes.Boss(rgbBuffer,b??bodyVision.PartialBox,livePlayerBox);if(!track.Reliable||b==null||b.Partial)liveBossBox.Full=false;var measured=RangeObservation.MeasureBoxes(livePlayerBox,liveBossBox,p.x,p.y,track.Reliable&&camera,vx,vy);liveRange=learner.Sight(now,p.x,p.y,b,track.Reliable&&camera,vx,vy,charging,airborne,falling,plume.X>=0&&plume.Score>=350, hazard!=null || (ceilingX>=0&&now-ceilingSeen<250),measured);learner.ObserveJumpRange(liveRange);liveRisk=learner.ObserveRisk(now,hudEstimated?-1:LastHealth,liveRange,p.x,plume.X,plume.X>=0&&plume.Score>=350&&now-plume.Seen<350,AdaptiveDodge.CornerLanding(p.x,p.y,b,track.Reliable&&camera,vx,vy,track.Confidence));learner.ObserveLateralRisk(liveRisk);PublishDiagnostic(now,p,b,hazard,overlayState);
          int edge=(p.x<180||p.x>460)?2:0;
          Pick defence=new Pick(); bool defenceIssued=false; string state="WAIT";
          if(camera)windows.Shift(CameraDx);
          if(b!=null && b.T<208 && b.B<285 && vy>90 && !charging && b.B>p.y-165) {
              if(now>=windows.Until) {
                  landingPick=learner.Choose(Skill.Landing,edge+(Math.Abs(vx)>220?1:0),LastHealth);
                  landingIssued=false;
              }
              windows.Project(now,p.x,b.L,b.R,b.B,vx,vy,landingPick);
          }
          landingL=windows.L; landingR=windows.R; landingDir=windows.Direction; landingUntil=windows.Until;
          bool ceilingRisk=ceilingX>=0&&Math.Abs(ceilingX-p.x)<66&&now-ceilingSeen<260;
          bool smokeRisk=plume.Threat(p.x,now)||now<smokeUntil;
          bool landingRisk=windows.Risk(now,p.x);
          bool chargeRisk=b!=null&&b.B>=267&&b.R-b.L>=110&&dist<150&&approach&&ground;
          bool riseRisk=b!=null&&track.Reliable&&camera&&vy< -90&&p.y-20>=b.T-50&&p.y-20<=b.B+28&&p.x>=b.L-36&&p.x<=b.R+36; bool threat=hazard!=null||ceilingRisk||smokeRisk||landingRisk||chargeRisk||riseRisk||now<ballUntil; if(riseRisk)lastDanger=now;
          bool nearBoss=track.Reliable&&b!=null&&p.x>=b.L-76&&p.x<=b.R+76&&p.y>=b.T-100&&p.y<=b.B+92;
          if(!hudEstimated)learner.Observe(now,LastHealth,LastSilk,p.x,p.y,CameraDx,CameraDy,camera,threat,nearBoss,
                          track.Reliable && b!=null?Math.Abs(b.X-p.x):-1);
          if(now<healEnd) {
              if(threat && LastSilk>=healSilk-2 && now-healStart>45) {
                  SetHeld(held,37,false);healEnd=now;Console.WriteLine("BELL BIND ABORT threat before spend");
              } else if(now-healStart>430 && LastSilk>=healSilk-2) {
                  SetHeld(held,37,false);healEnd=now;Console.WriteLine("BELL BIND NOT ACTIVATED - resume dodge");
              } else {PublishDiagnostic(now,p,b,hazard,"CURANDO");continue;}
          }
          if(b!=null && track.Reliable && retreat && Math.Abs(vx)>=95 && b.B>=267 && dist>=140 &&
             (b.X<155||b.X>485) && !threat) {
              lastClearRetreat=now;retreatConfidence=confidence;
              if(p.y<201&&b.T-p.y>=48)lastAirRetreat=now;
          }
          if(b!=null&&(approach||airborne))lastClearRetreat=lastAirRetreat=-10000;
          if(plume.Threat(p.x,now)&&now-lastSmoke>360&&now>=smokeUntil) {
              lastSmoke=now;bool uncertainSmoke=plume.Score<350;smokePick=learner.Choose(uncertainSmoke?Skill.SmokeConfidence:Skill.Smoke,edge+(plume.Tall?1:0),LastHealth);
              smokeIssued=false;smokeUntil=now+(uncertainSmoke?AdaptiveDodge.UncertainSmokeDuration(smokePick.Arm,plume.Tall):AdaptiveDodge.SmokeDuration(smokePick.Arm,plume.Tall));
              smokeDir=Math.Abs(dustX-p.x)<20?(p.x<320?1:-1):dustX>p.x?-1:1;
              if(p.x<165&&smokeDir<0||p.x>475&&smokeDir>0) {
                  smokeDir=-smokeDir;
                  if(!plume.Tall&&ground&&now-lastJump>650&&hazard==null)jumpMs=650;
              }
          }
          // 3. Incoming balls are a distinct hazard, not a target or the boss.
          if(hazard!=null){state="BALL";int dx=hazard.X-p.x;
             if(hazard.Y>=240&&ground&&now-lastJump>650&&Math.Abs(hazard.VX)>130&&Math.Abs(hazard.VY)<220&&hazard.VX*dx<0&&Math.Abs(dx)<145&&Math.Abs(dx)/Math.Max(1,Math.Abs(hazard.VX))<.48){defence=learner.Choose(Skill.Roll,edge+(Math.Abs(hazard.VX)>300?1:0),LastHealth);defenceIssued=true;fallIssued=false;fallPick=new Pick();jumpMs=GoWindows.RollHold(defence.Arm);Console.WriteLine("BELL ROLLING BELL CANDIDATE dx="+dx+" vx="+Math.Round(hazard.VX));ballDir=dx>=0?1:-1;ballUntil=now+340;steer=ballDir;}
             else if(GoWindows.FallingBell(dx,hazard.Y-p.y,hazard.VX,hazard.VY)){if(now>=ballUntil||fallPick.Kind!=Skill.Fall){fallPick=learner.Choose(Skill.Fall,edge+1,LastHealth);fallIssued=false;ballDir=GoWindows.BellSide(p.x,hazard.X,hazard.VX,hazard.VY,hazard.Y,p.y,fallPick.Arm);ballUntil=now+GoWindows.FallHold(fallPick.Arm);}steer=ballDir;if(!fallIssued){defence=fallPick;defenceIssued=true;fallIssued=true;}}
             else if(!ground&&hazard.Y>p.y+28&&Math.Abs(dx)<80)steer=dx>=0?1:-1;
          } else if(now<ballUntil){steer=ballDir;state="BALL-CROSS";}
          else if(ceilingX>=0&&Math.Abs(ceilingX-p.x)<62&&now-ceilingSeen<260){steer=ceilingX>p.x?-1:1;state="TECHO";if(!learner.Active(Skill.Fall)){defence=learner.Choose(Skill.Fall,edge,LastHealth);defenceIssued=true;ballDir=steer;ballUntil=now+GoWindows.FallHold(defence.Arm);}}else if(now<smokeUntil){steer=smokeDir;state="SMOKE";if(!smokeIssued){defence=smokePick;defenceIssued=true;smokeIssued=true;}}
          // 4. Do not chase into the landing footprint.
          else if(now<landingUntil){state="LANDING-CLEAR";if(p.x>=landingL&&p.x<=landingR){steer=landingDir;if((p.x<140&&steer<0)||(p.x>500&&steer>0))steer=-steer;if(!landingIssued){defence=landingPick;defenceIssued=true;landingIssued=true;}}else steer=0;}

          // Movement proposal and vetoes reuse V109. No order is emitted while ranking.
          if(state=="WAIT" && charging && !riseRisk) {
              state="CHARGE";
              Pick jump=learner.Choose(Skill.Charge,edge+(Math.Abs(vx)>300?1:0),LastHealth);
              bool imminent=dist<Math.Max(115,Math.Min(210,Math.Abs(vx)*AdaptiveDodge.Lead[jump.Arm]+45))&&dist> -50;
              if(ground&&imminent&&(approach||dist<35&&Math.Abs(vx)<75)&&vy> -90 &&
                 (!plume.Tall||now-dustSeen>260)&&now-lastJump>650) {
                  jumpMs=AdaptiveDodge.Hold[jump.Arm]; defence=jump; defenceIssued=true;
              } else if(!ground && overlap && p.y>b.T-35)steer=vx>=0?-1:1;
              else if(ground && retreat && dist>30 && dist<190)steer=side;
          }
          if(state=="WAIT"&&riseRisk){state="ASCENSO"; double futureCenter=b.X+vx*.12;steer=futureCenter>=p.x?-1:1;if(p.x<145&&steer<0||p.x>495&&steer>0)steer=-steer;if(!learner.Active(Skill.Evade)){defence=learner.Choose(Skill.Evade,edge+(ground?0:1),LastHealth);defenceIssued=true;}}
          if(state=="WAIT" && airborne) {
              state="AIR";
              int gap=p.y-b.B;
              if(!falling&&gap>95&&Math.Abs(b.X-p.x)>42&&Math.Abs(b.X-p.x)<210)steer=side;
              if(falling&&gap<110&&overlap)steer=-side;
          }
          if(state=="WAIT" && b!=null) {
              state="RECOVERY";
              if(dist>32&&dist<200&&!approach&&b.B>=260)steer=side;
              else if(dist<12&&dist> -90)steer=-side;
          }
          if(state=="WAIT"){if(now<1500&&p.x>420)steer=-1;else if(!seenRealBoss&&now>1800&&now<5500&&p.x<425&&ground)steer=1;else if(p.x<270)steer=1;else if(p.x>380)steer=-1;}
          if(p.x<125&&steer<0)steer=0;if(p.x>515&&steer>0)steer=0;
          
          bool reentry=observedPlume>=0 && plume.X<0 && steer*(observedPlume-p.x)>0 &&
              Math.Abs(observedPlume-p.x)<155 && !threat && now>=landingUntil &&
              (state=="WAIT"||state=="AIR"||state=="RECOVERY"||state=="CENTRO");
          if(reentry && !returnIssued) {
              if(!returnChosen) {
                  returnChoice=learner.Choose(Skill.SmokeReturn,edge+(observedTall?1:0),LastHealth);
                  returnChosen=true;
              }
              int wait=returnChoice.Arm==1?180:returnChoice.Arm==2?420:0;
              if(now-observedPlumeAt<190+wait) {steer=0;state="REENTRADA-EVAL";}
              else {defence=returnChoice;defenceIssued=true;}
          }
          bool reflexImminent=liveReflex.Confirmed&&(liveReflex.Kind==1||liveReflex.Kind==2)&&liveReflex.ETA>=0&&liveReflex.ETA<=150; if(reflexImminent&&steer==0&&jumpMs==0){int dir=liveReflex.X>=p.x?-1:1;if((p.x<145&&dir<0)||(p.x>495&&dir>0))dir=-dir;steer=dir;if(!learner.Active(Skill.Evade)){defence=learner.Choose(Skill.Evade,edge+(ground?0:1),LastHealth);defenceIssued=true;}state="REFLEJO ETA";} bool urgent=threat || jumpMs>0 || reflexImminent;
          bool busy=now<hitEnd || now<castEnd;
          if(urgent)sidestepUntil=-1;
          if(now<sidestepUntil && camera &&
             (sidestep<0?p.x>145:p.x<495)) {
              if(!Safe())return 4;
              SetDirection(held,sidestep);
              PublishDiagnostic(now,p,b,hazard,"DODGE");continue;
          }
          sidestepUntil=-1;
          bool risk=urgent || now<landingUntil || state=="REENTRADA-EVAL" || !camera || busy;
          bool clean=b!=null && track.Reliable;
          Pick bind=learner.Choose(Skill.Heal,ground?0:1,LastHealth);
          bool separated=clean && retreat && Math.Abs(vx)>100 && Math.Abs(vy)<210;
          long sinceRetreat=now-(ground?lastClearRetreat:lastAirRetreat);
          int retained=(int)Math.Max(0,retreatConfidence-sinceRetreat/10);
          bool recent=b==null && !track.Seen && sinceRetreat<=220 && retained>=65;
          bool airWindow=!ground && p.y<201 && p.x>130 && p.x<510 && now-lastHealAttempt>650 &&
              now-lastHit>=220 && now-lastDanger>350 && now-lastToss>1400 && now-lastSmoke>500 &&
              ((separated && charging && dist>110 && b.T-p.y>=55) || recent);
          bool floorWindow=ground && p.x>175 && p.x<465 && now-lastHealAttempt>850 && now-lastHit>=280 &&
              now-lastDanger>650 && now-lastToss>1500 && now-lastSmoke>350 && (dustX<0||Math.Abs(dustX-p.x)>150) &&
              ((separated && b.B>275 && (dist>195 ||
                (dist>=140 && dist+Math.Abs(vx)*.30>=215 && track.Confidence>=.80))) || recent);
          bool alt=wantHeal&&clean&&retreat&&Math.Abs(vx)>=95&&Math.Abs(vy)<210&&now-lastHit>=160&&now-lastSmoke>300&&now-lastDanger>300&&
              (ground?(p.x>165&&p.x<475&&now-lastHealAttempt>850&&dist>140&&b.B>270):
               (p.y<205&&p.x>130&&p.x<510&&now-lastHealAttempt>650&&charging&&dist>90&&b.T-p.y>=48));
          bool recentAlt=wantHeal&&b==null&&!track.Seen&&sinceRetreat<=350&&retained>=65&&now-lastHit>=160&&now-lastDanger>300&&now-lastSmoke>300&&
              (ground?(p.x>165&&p.x<475&&now-lastHealAttempt>850):(p.y<205&&p.x>130&&p.x<510&&now-lastHealAttempt>650));
          int bindMask=((airWindow||floorWindow)?1:0)|(alt?2:0)|(recentAlt?4:0);
                    if(bindMask!=0)bind=learner.ChooseAvailable(Skill.Heal,ground?0:1,LastHealth,bindMask);
          // Offer a previously excluded but visually observed option to the same learner.
          // Distinct contexts preserve old timing experience; the choice is still competitive.
          bool newBindCandidate=bindMask==0 && wantHeal && clean && now-lastHealAttempt>850
              && !learner.Active(Skill.Heal);
          if(newBindCandidate){bindMask=7;bind=learner.ChooseAvailable(Skill.Heal,ground?2:3,LastHealth,bindMask);}
          bool quietHiddenBind=bindMask==0&&wantHeal&&!hudEstimated&&!clean&&camera&&!risk&&now-lastHealAttempt>850&&now-lastDanger>350&&now-lastSmoke>350&&now-lastHit>160&&now-lastToss>650&&p.x>130&&p.x<510; if(quietHiddenBind){bindMask=7;bind=learner.ChooseAvailable(Skill.Heal,ground?2:3,LastHealth,bindMask);} bool canBind=windows.CanBind(now,bind.Context,wantHeal && bindMask!=0,
                                        risk || learner.Active(Skill.Heal),bind.Arm);
          bool toss=clean && now-lastToss<=650 && p.y-18>=b.T-12 && p.y-18<=b.B+12 &&
                    dist>=22 && dist<=190 && Math.Abs(vy)<180;
          bool flat=clean && ground && b.B>=267 && b.T>=185 && dist>=45 && dist<=155 &&
                    Math.Abs(vy)<90 && now-lastToss>=1500;
          bool air=clean && !ground && p.y-18>=b.T-8 && p.y-18<=b.B+8 && dist>=30 && dist<=140 && Math.Abs(vy)<100;
          bool opening=casts<2 && now-lastCast>=10000 && LastHealth>=4 && LastSilk>=95 && clean &&
              (b.Face || b.N>=6200) && (toss||flat||air) && !approach && !risk && now-lastHit>=260 &&
              now-lastDanger>=500 && now-lastSmoke>=450 && p.x>=160 && p.x<=480;
          bool canCast=false;
          if(!opening){castCandidate=-1;castFace=0;}
          else {
              int ctx=toss?(ground?1:2):ground?0:3;
              if(castFace!=side || castCandidate<0 || ctx!=castContext) {
                  castCandidate=now;castFace=side;castContext=ctx;
                  castChoice=learner.Choose(Skill.Spear,ctx,LastHealth);
              }
              canCast=lastDir==side && now>=turnUntil && now-castCandidate>=(castChoice.Arm==1?90:castChoice.Arm==2?35:60);
          }
          // Only consider spending for a single missing mask in a real resource tradeoff.
          // A last missing mask is an available choice, not a mandatory bind or veto.
          needle.Evaluate(learner,gate,now,lastHit,LastHealth,p.x,p.y,ground,state=="RECOVERY",
                          b,vx,vy,risk || !clean);
          // A voluntary evasive sidestep competes with attacks; compulsory movement never explores.
          int evade=steer;
          if(!defenceIssued && !risk && clean && !learner.Defending &&
             ((approach && dist>0 && dist<185) || (overlap && falling) ||
              (dist>=0 && dist<54 && !retreat) || (retreat && dist>=110 && canBind))) {
              evade=-side;
              if(p.x<145 && evade<0 || p.x>495 && evade>0)evade=0;
              if(evade!=0){defence=learner.Choose(Skill.Evade,edge+(ground?0:1),LastHealth);defenceIssued=true;}
          }
          bool canMove=jumpMs>0 || (evade!=0 && (urgent || (defenceIssued && !busy)));
          var frame=new ChoiceFrame {
              Time=now,Hp=LastHealth,Silk=LastSilk,Reflex=liveReflex,Air=!ground,Plume=reentry||smokeRisk,Range=liveRange,Risk=liveRisk,CanStepLeft=liveRisk.Valid&&p.x>145&&!learner.Defending,CanStepRight=liveRisk.Valid&&p.x<495&&!learner.Defending,CanJump=ground&&liveRange.Valid&&liveRange.JumpGap>0&&now-lastAttackJump>850&&now>=jumpEnd&&!learner.Defending,
              MustAvoid=urgent,Blocked=risk,CanMove=canMove,Normal=needle.Normal,Down=needle.Pogo,
              Cast=canCast&&!hudEstimated,Bind=canBind&&!hudEstimated,BindConfidence=quietHiddenBind?65:recent?retained:confidence,Approaching=approach,
              Confidence=recent?retained:confidence,DX=b==null?640:b.X-p.x,DY=b==null?0:b.Y-p.y,VX=vx,VY=vy
          };
          if(learner.Waiting && !urgent && !risk) {
              SetHeld(held,65,false);SetHeld(held,68,false);
              PublishDiagnostic(now,p,b,hazard,"WAIT");continue;
          }
          if(urgent || risk)learner.StopWait();
          Decision decision=learner.Select(frame);SpecialistCoachV141.Observe(frame,decision);long decisionMs=sw.ElapsedMilliseconds-now;decisionLatencySum+=decisionMs;decisionLatencyMax=Math.Max(decisionLatencyMax,decisionMs);decisionLatencyCount++;if(now-decisionLatencyReport>=1000){Console.WriteLine("DECISION LATENCY avg_ms="+(decisionLatencySum/(double)Math.Max(1,decisionLatencyCount)).ToString("F1")+" max_ms="+decisionLatencyMax+" n="+decisionLatencyCount);int pf=Math.Max(1,measuredFrames-(int)profileFrames);double unit=1000.0/Stopwatch.Frequency;Console.WriteLine("LATENCY DETAIL capture_ms="+((captureTicks-profileCap)*unit/pf).ToString("F2")+" detect_ms="+((detectTicks-profileDetect)*unit/pf).ToString("F2")+" body_ms="+(bodyTicks*unit/Math.Max(1,bodyCount)).ToString("F2")+" ring_ms="+(ringTicks*unit/Math.Max(1,ringCount)).ToString("F2"));profileFrames=measuredFrames;profileCap=captureTicks;profileDetect=detectTicks;bodyTicks=ringTicks=bodyCount=ringCount=0;decisionLatencyMax=0;decisionLatencySum=0;decisionLatencyCount=0;decisionLatencyReport=now;}
          MoveKind action=decision.Action;
          if(!Safe())return 4;
          if(sw.ElapsedMilliseconds-now>80) {
              ReleaseHeld(held);learner.Lost();track.Reset();continue;
          }
          if(urgent) {
              SetHeld(held,88,false);SetHeld(held,87,false);SetHeld(held,83,false);SetHeld(held,70,false);
          }
          if(action==MoveKind.Bind) {
              ReleaseHeld(held);SetHeld(held,37,true);
              healStart=lastHealAttempt=now;healSilk=LastSilk;healEnd=now+1350;heals++;
              learner.Commit(decision,bind,sw.ElapsedMilliseconds,p.x,p.y);
              Console.WriteLine("BELL BIND ground="+ground+" id="+learner.LastId);
              PublishDiagnostic(now,p,b,hazard,"CURANDO");continue;
          }
          if(action==MoveKind.Spear) {
              SetHeld(held,88,false);SetHeld(held,87,false);SetHeld(held,83,false);
              SetHeld(held,65,false);SetHeld(held,68,false);SetHeld(held,70,true);
              lastCast=lastHit=sw.ElapsedMilliseconds;castEnd=lastCast+70;
              castSilk=LastSilk;castPending=true;casts++;castCandidate=-1;
              learner.Commit(decision,castChoice,lastCast,p.x,p.y);learner.StartResource(decision,learner.LastId,lastCast);spearEvidenceId=learner.LastId;spearEvidenceStart=lastCast;spearEvidenceIndex=1;captureEvidence(spearEvidenceId,0,LastHealth,LastSilk);
              Console.WriteLine("BELL SILK SPEAR ORDER toss="+toss+" ground="+ground+
                  " distance="+dist+" silk="+LastSilk+" id="+learner.LastId);
              PublishDiagnostic(now,p,b,hazard,"LANZA");continue;
          }
          if(action==MoveKind.StepLeft||action==MoveKind.StepRight){
              int direction=action==MoveKind.StepLeft?-1:1;
              Pick lateral=learner.Choose(Skill.Lateral,(direction<0?0:1)+(ground?0:2),LastHealth);
              SetDirection(held,direction);
              sidestep=direction;sidestepUntil=now+GoWindows.FallHold(lateral.Arm);
              learner.Commit(decision,lateral,sw.ElapsedMilliseconds,p.x,p.y);
              Console.WriteLine("BELL LEARNED STEP "+direction+" risk="+Math.Round(liveRisk.Score*100)+" id="+learner.LastId);
              PublishDiagnostic(now,p,b,hazard,"PASO ELEGIDO");continue;
          }
          if(action==MoveKind.Jump) {
              Pick jump=learner.Choose(Skill.AttackJump,liveRange.JumpGap>45?1:0,LastHealth);
              int duration=jump.Arm==1?240:jump.Arm==2?380:140;
              int direction=liveRange.DX>0?1:liveRange.DX<0?-1:0;
              SetDirection(held,direction);SetHeld(held,32,true);
              jumpEnd=now+duration;lastJump=lastAttackJump=now;jumps++;
              learner.Commit(decision,jump,sw.ElapsedMilliseconds,p.x,p.y);
              Console.WriteLine("BELL LEARNED JUMP gap="+liveRange.JumpGap+" duration="+duration+" id="+learner.LastId);
              PublishDiagnostic(now,p,b,hazard,"SALTO ELEGIDO");continue;
          }
          bool strike=action==MoveKind.Strike || action==MoveKind.Pogo;
          bool down=action==MoveKind.Pogo,up=!down && needle.Up;
          if(action==MoveKind.Dodge) {
              steer=evade;
              if(jumpMs>0) {SetHeld(held,32,true);jumpEnd=now+jumpMs;lastJump=now;jumps++;}
          } else if(strike)steer=down?needle.PogoSteer:needle.NormalSteer;
          else if(decision.Competitive || risk)steer=0;
          else if(needle.Align!=0)steer=needle.Align;
          else if(opening)steer=side;
          if(steer>=0)SetHeld(held,65,false);
          if(steer<=0)SetHeld(held,68,false);
          if(steer!=0)SetHeld(held,steer<0?65u:68u,true);
          gate.Moved(steer,sw.ElapsedMilliseconds);
          if(steer!=0 && steer!=lastDir){turnUntil=sw.ElapsedMilliseconds+AttackGate.TurnMs;lastDir=steer;}
          if(action==MoveKind.Dodge && defenceIssued && (steer!=0||jumpMs>0) &&
             (!learner.Active(defence.Kind) || jumpMs>0)) {
              learner.Commit(decision,defence,sw.ElapsedMilliseconds,p.x,p.y);
              if(defence.Kind==Skill.SmokeReturn)returnIssued=true;
              if(defence.Kind==Skill.Evade) {
                  sidestep=steer;sidestepUntil=now+GoWindows.FallHold(defence.Arm);
              }
          } else if(strike) {
              SetHeld(held,87,up);SetHeld(held,83,down);SetHeld(held,88,true);
              lastHit=sw.ElapsedMilliseconds; hitEnd=lastHit+55; attacks++;
              learner.Commit(decision,down?needle.PogoPick:needle.NormalPick,lastHit,p.x,p.y);evidenceId=learner.LastId;evidenceStart=lastHit;evidenceIndex=1;captureEvidence(evidenceId,0,LastHealth,LastSilk);
              Console.WriteLine("BELL strike "+state+" up="+up+" down="+down+" t="+now+" id="+learner.LastId);
          } else if(action==MoveKind.Wait && decision.Competitive)learner.Pause(decision);
          PublishDiagnostic(now,p,b,hazard,state+" "+action+" "+confidence);
        }
        if(!Safe())Console.WriteLine("BELL STOP: focus changed or Escape");
        return 0;
      }finally{ReleaseHeld(held);if(inputProbe!=null){inputProbe.Lost();inputProbe.Report();inputProbe=null;}Console.WriteLine("INPUT ACCEPTED events="+(keyAccepted-acceptedBefore));learner.Finish();learner.FinishResource();learner.FinishSight();learner.FinishRisk();learner.FinishReflex();if(hudEstimated){LastHealth=-1;LastSilk=-1;}Console.WriteLine("ATTACK EVIDENCE "+evidenceCount+" requested, "+evidenceDropped+" dropped; no inferred hit");if(!continuousOverlay){overlayStop=true;overlayStarted=false;}Quiet=false;Console.WriteLine("BELL END frames="+frames+" attacks="+attacks+" jumps="+jumps+" heals="+heals+" spears="+casts+" health="+LastHealth+" fps="+Math.Round(frames*1000.0/Math.Max(1,sw.ElapsedMilliseconds),1));}
    }
    static int MossCross(int milliseconds,int dir){
      if(milliseconds<500||milliseconds>1100||!Safe())return 6;
      MossFight=true;GenericEnemySearch=true;AirTargetSearch=true;LocalTargetSearch=true;
      List<uint> held=new List<uint>();Stopwatch sw=Stopwatch.StartNew();long strikeEnd=0,lastStrike=-500;int strikes=0,frames=0;
      try{ if(!Observe("Before crossing")||LastPlayer==null||LastHealth<1)return 6;
        SetHeld(held,dir<0?65u:68u,true);SetHeld(held,32,true);
        while(sw.ElapsedMilliseconds<milliseconds&&Safe()){
          long now=sw.ElapsedMilliseconds;if(now>=strikeEnd){SetHeld(held,88,false);SetHeld(held,87,false);SetHeld(held,83,false);}
          Observe("Cross frame");frames++;if(LastHealth<=0)return 7;if(LastPlayer==null){Thread.Sleep(5);continue;}
          int dx=ProjectileX-LastPlayer.x,dy=ProjectileY-LastPlayer.y;bool ball=ProjectileX>=0&&dx*dir>=-8&&Math.Abs(dx)<78&&dy>=-95&&dy<=45;
          int ex=EnemyX-LastPlayer.x,ey=EnemyY-LastPlayer.y;bool foe=EnemyX>=0&&ex*dir>0&&Math.Abs(ex)<65&&ey>=-55&&ey<=70;
          if((ball||foe)&&now-lastStrike>=190){int delta=ball?dy:ey;bool up=delta<-48&&Math.Abs(ball?dx:ex)<43;bool down=delta>32;SetHeld(held,87,up);SetHeld(held,83,down);SetHeld(held,88,true);lastStrike=now;strikeEnd=now+55;strikes++;Console.WriteLine("Cross strike "+(ball?"projectile":"enemy")+" dx="+(ball?dx:ex)+" dy="+delta);}
          Thread.Sleep(5);
        }
        return 0;
      }finally{ReleaseHeld(held);Console.WriteLine("CROSS: "+frames+" frames; "+strikes+" strikes; health="+LastHealth);}
    }
    static int MossPass(int seconds,int direction) {
      if(seconds<1||seconds>6||!Safe())return 6;
      MossFight=true;GenericEnemySearch=true;AirTargetSearch=true;LocalTargetSearch=true;
      List<uint> held=new List<uint>();TargetLock foe=new TargetLock(),proj=new TargetLock();
      Stopwatch sw=Stopwatch.StartNew();int frames=0,attacks=0,jumps=0,miss=0,zero=0,firstHealth=-1,healCount=0;
      long lastStrike=-1000,lastJump=-1000,strikeUntil=0,jumpUntil=0,holdUntil=0;
      try{
        while(sw.ElapsedMilliseconds<seconds*1000&&Safe()){
          long now=sw.ElapsedMilliseconds;
          if(now>=strikeUntil){SetHeld(held,88,false);SetHeld(held,87,false);SetHeld(held,83,false);}
          if(now>=jumpUntil)SetHeld(held,32,false);
          bool seen=Observe("Moss pass");frames++;
          if(LastHealth<=0){if(++zero>=4)return 7;}else zero=0;
          if(firstHealth<0&&LastHealth>0)firstHealth=LastHealth;
          if(!seen||LastPlayer==null){if(++miss>=5){SetHeld(held,65,false);SetHeld(held,68,false);}if(miss>=12)return 7;continue;}miss=0;
          if(LastHealth<=2&&LastSilk>=85&&now>holdUntil&&healCount==0){ReleaseHeld(held);Heal(true);healCount++;continue;}
          if(LastHealth<=1&&LastSilk<85){Console.WriteLine("Critical: stop passage");return 7;}
          int gap=FindGap(direction);if(gap>=0&&gap<45){Console.WriteLine("Potential gap; stop");return 8;}
          TrackTarget(foe);int oldX=proj.X,oldY=proj.Y;
          proj.Push(ProjectileX,ProjectileY,CameraDx,CameraDy,CameraVotes>=4);
          int dx=foe.X-LastPlayer.x,dy=foe.Y-LastPlayer.y;
          bool enemy=foe.X>=0&&foe.Frames>=2;
          int steer=direction;
          bool dangerGround=enemy&&dx*direction>0&&Math.Abs(dx)<115&&Math.Abs(dx)>25&&dy>=-30&&dy<=36;
          bool projectileLow=proj.X>=0&&oldX>=0&&proj.Frames>=2&&proj.Motion>=4&&Math.Abs(proj.X-LastPlayer.x)<75&&proj.Y-LastPlayer.y>-42&&proj.Y-LastPlayer.y<35;
          if((dangerGround||projectileLow)&&now-lastJump>920){SetHeld(held,32,true);jumpUntil=now+450;lastJump=now;jumps++;Console.WriteLine("Pass jump "+dx+","+dy);}
          bool up=enemy&&dy<-28&&dy>=-98&&Math.Abs(dx)<55;
          bool down=enemy&&dy>28&&dy<80&&Math.Abs(dx)<50&&now<jumpUntil;
          bool side=enemy&&Math.Abs(dx)<78&&Math.Abs(dx)>8&&dy>=-42&&dy<=35;
          if((up||down||side)&&now-lastStrike>260){
            SetHeld(held,87,up);SetHeld(held,83,down);if(side&&!up&&!down)steer=dx<0?-1:1;
            SetHeld(held,88,true);strikeUntil=now+65;lastStrike=now;attacks++;
            Console.WriteLine("Pass strike "+dx+","+dy+" up="+up+" down="+down);
          }
          SetHeld(held,65,steer<0);SetHeld(held,68,steer>0);Thread.Sleep(5);
        }
        return 0;
      }finally{ReleaseHeld(held);Console.WriteLine("PASS: "+frames+" frames; "+Math.Round(1000.0*frames/Math.Max(1,sw.ElapsedMilliseconds),1)+" fps; strikes="+attacks+" jumps="+jumps+" health="+LastHealth);}
    }
    // Stationary defense for approaching flying enemies: no blind movement over ledges.
    static int AirDefense(int seconds) {
      if(seconds<1||seconds>25||!Safe())return 6;
      StationaryAirDefense=true;AirTargetSearch=true;LocalTargetSearch=true;GenericEnemySearch=false;
      var held=new List<uint>();var track=new TargetLock();var clock=Stopwatch.StartNew();
      long lastStrike=-1000,release=0,turnRelease=0;int strikes=0,frames=0,health=-1,missing=0,critical=0,face=0;
      try {while(clock.ElapsedMilliseconds<seconds*1000&&Safe()){
        long t=clock.ElapsedMilliseconds;
        if(t>=release){SetHeld(held,88,false);SetHeld(held,87,false);SetHeld(held,83,false);}
        if(t>=turnRelease){SetHeld(held,65,false);SetHeld(held,68,false);}
        bool visible=Observe("Stationary aerial defense"); frames++;
        if(LastHealth<=1){if(++critical>=3){Console.WriteLine("Critical health confirmed");return 7;}}else critical=0;
        if(!visible||LastPlayer==null){if(++missing>=8)return 7;continue;} missing=0;
        if(health<0) health=LastHealth;
        if(LastHealth<health&&LastHealth>0){health=LastHealth;if(LastHealth<=3&&LastSilk>=85){ReleaseHeld(held);Heal(true);health=LastHealth;}}
        TrackTarget(track); if(!track.Ready)continue;
        int dx=track.X-LastPlayer.x,dy=track.Y-LastPlayer.y,dir=dx<0?-1:1;
        // A near enemy above the head is handled by an upward strike, not a jump into it.
        bool up=dy<-30&&dy>=-92&&Math.Abs(dx)<=42;
        bool down=dy>28&&dy<=62&&Math.Abs(dx)<=30;
        bool side=Math.Abs(dx)<=72&&Math.Abs(dx)>=8&&dy>=-47&&dy<=35;
        if((up||down||side)&&t-lastStrike>=270){
          if(!up&&!down&&dir!=face){SetHeld(held,dir<0?65u:68u,true);turnRelease=t+27;face=dir;}
          SetHeld(held,87,up);SetHeld(held,83,down);SetHeld(held,88,true);release=t+70;lastStrike=t;strikes++;
          Console.WriteLine("AIR DEFENSE strike "+strikes+" dx="+dx+" dy="+dy+" up="+up);
        }
        Thread.Sleep(4);
      }return 0;}finally{ReleaseHeld(held);StationaryAirDefense=AirTargetSearch=LocalTargetSearch=false;Console.WriteLine("AIR DEFENSE: frames="+frames+" strikes="+strikes+" health="+LastHealth+" fps="+Math.Round(1000.0*frames/Math.Max(1,clock.ElapsedMilliseconds),1));}
    }
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    static int ClickGame(int x,int y){if(!IsGameFocused()||x<0||x>=640||y<0||y>=360)return 6;IntPtr wnd=GetForegroundWindow();RECT rc;POINT pt=new POINT();POINT prev;if(!GetClientRect(wnd,out rc)||!ClientToScreen(wnd,ref pt)||!GetCursorPos(out prev))return 6;Rectangle play=GameViewport(rc.right-rc.left,rc.bottom-rc.top);int px=pt.x+play.X+play.Width*x/640,py=pt.y+play.Y+play.Height*y/360;if(!IsGameFocused()||!SetCursorPos(px,py))return 6;Thread.Sleep(90);if(!IsGameFocused())return 6;INPUT a=new INPUT(),b=new INPUT();a.type=0;b.type=0;a.data.mouse.flags=2;b.data.mouse.flags=4;SendInput(2,new INPUT[]{a,b},Marshal.SizeOf(typeof(INPUT)));Thread.Sleep(180);return 0;}
    static bool MatchGameReference(Bitmap reference,double maxMean,double minMatch){
        long err=0;int count=0,ok=0;
        for(int y=69;y<316;y+=13)for(int x=52;x<592;x+=13){
            if(x>220&&x<370&&y>220)continue;if(x<210&&y>195&&y<284)continue;
            Color a=reference.GetPixel(x,y),b=captureBuffer.GetPixel(x,y);
            int d=(Math.Abs(a.R-b.R)+Math.Abs(a.G-b.G)+Math.Abs(a.B-b.B))/3;
            err+=d;count++;if(d<28)ok++;
        }
        Console.WriteLine("REFERENCE mean="+((double)err/Math.Max(1,count)).ToString("F1")+" match="+((double)ok/Math.Max(1,count)).ToString("F2"));
        return count>100&&(double)err/count<maxMean&&(double)ok/count>=minMatch;
    }
    static void RoutePreview(){
      if(!continuousOverlay||!Safe())return;long now=routeClock.ElapsedMilliseconds;
      if(now-routePreviewAt<10)return;routePreviewAt=now;bool prev=Quiet;Quiet=true;Observe("Ruta");Quiet=prev;routeFrames++;
      if(now-routeRateAt>=1000){overlayFps10=(int)Math.Round(routeFrames*10000.0/Math.Max(1,now-routeRateAt));routeFrames=0;routeRateAt=now;}
      NavigationCoachV142.Observe(rgbBuffer,now,LastHealth);PublishDiagnostic(now,LastPlayer,null,null,"RUTA VISUAL");
    }
    static int RockCandidate(){
      int bestX=-1,bestY=-1;double best=-999;
      for(int y=108;y<=138;y+=2)for(int x=65;x<575;x+=2){
        double core=0,top=0,bottom=0,left=0,right=0;int n=0;
        for(int dx=-18;dx<=18;dx+=6)for(int dy=-4;dy<=4;dy+=4){core+=Lum(x+dx,y+dy);top+=Lum(x+dx,y-19+dy);bottom+=Lum(x+dx,y+19+dy);left+=Lum(x-31+dy,y+dx/3);right+=Lum(x+31+dy,y+dx/3);n++;}
        core/=n;top/=n;bottom/=n;left/=n;right/=n;
        double min=Math.Min(Math.Min(top,bottom),Math.Min(left,right));
        if(core>93||min-core<18)continue;
        double score=(top+bottom+left+right)/4-core+(min-core)*.7;
        if(score>best){best=score;bestX=x;bestY=y;}
      }
      Console.WriteLine("ROCK visual "+bestX+","+bestY+" contrast="+best.ToString("F1"));
      return best>35?bestX:-1;
    }
    static int RockFile(string path){using(var b=new Bitmap(path)){using(var scaled=new Bitmap(VW,VH,PixelFormat.Format24bppRgb)){using(var g=Graphics.FromImage(scaled))g.DrawImage(b,0,0,VW,VH);Detect(scaled);return RockCandidate()>=0?0:1;}}}
    static int TemplatePlatformX(Bitmap reference){
      // Reference patch around the small floating stone at x276..325, y108..132.
      int bestX=-1;double best=999;
      for(int cy=80;cy<155;cy+=4)for(int cx=70;cx<570;cx+=4){long e=0;int n=0;
        for(int dy=0;dy<21;dy+=4)for(int dx=0;dx<46;dx+=5){Color a=reference.GetPixel(238+dx,115+dy),b=captureBuffer.GetPixel(cx-23+dx,cy+dy);e+=Math.Abs(a.R-b.R)+Math.Abs(a.G-b.G)+Math.Abs(a.B-b.B);n++;}
        double score=(double)e/(n*3);if(score<best){best=score;bestX=cx;}
      }
      Console.WriteLine("ROUTE FLOAT x="+bestX+" score="+best.ToString("F1"));return best<22?bestX:-1;
    }
    static int VerifyEntry(Bitmap arena){
      for(int attempt=0;attempt<4&&Safe();attempt++){
        Observe("Entry check");if(LastHealth!=5)return 6;
        if(LastPlayer!=null&&LastPlayer.x>=215&&LastPlayer.x<=380&&MatchGameReference(arena,28,.66))return 0;
        int stage=ArenaEntry146.Classify(captureBuffer);if(stage<0)return 6;
        Thread.Sleep(110);Observe("Confirm entry landmark");
        if(LastHealth!=5||ArenaEntry146.Classify(captureBuffer)!=stage)return 6;
        if(stage==3&&LastPlayer!=null){Console.WriteLine("ENTRY verified arena center");return 0;}
        if(stage==3)return 6;
        Console.WriteLine("ENTRY stage="+stage+"; verify next landmark");
        int rc=stage==0?Main(new[]{"D+SPACE:380","D:250","WAIT:200"}):Main(new[]{"D:400","WAIT:200"});
        if(rc!=0)return rc;Observe("Entry progress");
        int next=ArenaEntry146.Classify(captureBuffer);if(LastHealth!=5)return 6;
        if(next<=stage&&!(LastPlayer!=null&&MatchGameReference(arena,28,.66))){Console.WriteLine("ENTRY STOP no verified progress");return 6;}
      }return 6;
    }
    static int RunVisualRoute(Bitmap platformRef,Bitmap junctionLeft,Bitmap junctionRight,Bitmap moundRef,Bitmap arena,bool startAtRock=false){
       int rc=0;if(!startAtRock){rc=Main(new[]{"D:350","WAIT:180","SPACE:200","D+SPACE:650","WAIT:250"});if(rc!=0)return rc;
       RoutePreview();Observe("First shelf");if(LastHealth!=5)return 6;
       if(LastPlayer==null||LastPlayer.y>240){rc=Main(new[]{"A:600","WAIT:180","SPACE:300","D+SPACE:650","WAIT:240"});if(rc!=0)return rc;Observe("Recovered shelf");}
       if(LastPlayer==null||LastPlayer.y<120||LastPlayer.y>240){
           bool same=false;using(Bitmap r=new Bitmap(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"route-occluded-shelf-v95.png"))){same=LastHealth==5&&MatchGameReference(r,22,.70);}
           if(same){rc=Main(new[]{"A:180","WAIT:120","SPACE:250","D+SPACE:500","WAIT:250"});if(rc!=0)return rc;Observe("Occluded shelf recovered");}
       }if(LastPlayer==null||LastHealth!=5||LastPlayer.y<120||LastPlayer.y>240){Console.WriteLine("ROUTE STOP cannot verify first shelf");return 6;}
       rc=Main(new[]{"D:1000","WAIT:220"});if(rc!=0)return rc;Observe("Find floating platform");}else{Observe("Resume verified rock");if(LastPlayer==null||LastHealth!=5||LastPlayer.y<145||LastPlayer.y>240||RockCandidate()<0){Console.WriteLine("ROUTE STOP resume not verified");return 6;}}
       for(int n=0;n<5;n++){
         int x=RockCandidate();if(x<0)x=TemplatePlatformX(platformRef);
         if(LastPlayer==null||LastHealth!=5)return 6;
         string root=AppDomain.CurrentDomain.BaseDirectory;bool aligned=false;
         using(Bitmap a=new Bitmap(System.IO.Path.Combine(root,"route-aligned-v90.png"))){aligned=MatchGameReference(a,15,.78);}
         if(!aligned&&x<0){bool confirmed=false;using(Bitmap prior=new Bitmap(System.IO.Path.Combine(root,"route-before-rock-v90.png"))){confirmed=MatchGameReference(prior,21,.70);}
           if(confirmed){rc=Main(new[]{"D:500","WAIT:200"});if(rc!=0)return rc;Observe("After confirmed approach");using(Bitmap a=new Bitmap(System.IO.Path.Combine(root,"route-aligned-v90.png")))aligned=LastPlayer!=null&&LastHealth==5&&MatchGameReference(a,17,.74);}
         }
         if(aligned){rc=Main(new[]{"D:160","WAIT:120","SPACE:220","A+SPACE:230","SPACE:350","WAIT:250"});if(rc!=0)return rc;Observe("Verified side jump");if(LastPlayer!=null&&LastPlayer.y<145)break;continue;}
         if(x<0){Console.WriteLine("ROUTE STOP no platform");return 6;}
         int diff=x-LastPlayer.x;if(Math.Abs(diff)>60){int moveMs=Math.Max(100,Math.Min(550,Math.Abs(diff)*4));rc=Main(new[]{(diff>0?"D":"A")+":"+moveMs,"WAIT:180"});if(rc!=0)return rc;Observe("Realign floating rock");continue;}int duration=Math.Max(50,Math.Min(320,(int)Math.Round(Math.Abs(diff)*5.0)));
         if(Math.Abs(diff)<26)rc=diff>=0?Main(new[]{"A:240","WAIT:120","SPACE:220","D+SPACE:240","SPACE:350","WAIT:250"}):Main(new[]{"D:160","WAIT:120","SPACE:220","A+SPACE:230","SPACE:350","WAIT:250"});else if(diff<0&&diff>=-60)rc=Main(new[]{"D:80","WAIT:120","SPACE:220","A+SPACE:200","SPACE:350","WAIT:250"});else if(diff>0&&diff<=60)rc=Main(new[]{"A:80","WAIT:120","SPACE:220","D+SPACE:200","SPACE:350","WAIT:250"});
         else rc=Main(new[]{"SPACE:180",(diff>0?"D":"A")+"+SPACE:"+duration,"SPACE:350","WAIT:250"});
         if(rc!=0)return rc;Observe("Check platform landing");
         if(LastPlayer!=null&&LastPlayer.y<145)break;
       }
       if(LastPlayer==null||LastPlayer.y>=145){Console.WriteLine("ROUTE STOP platform jump failed");return 6;}
       rc=Main(new[]{"SPACE:850","WAIT:650"});if(rc!=0)return rc;Observe("Verify junction");
       bool onRight=MatchGameReference(junctionRight,32,.55),onLeft=!onRight&&MatchGameReference(junctionLeft,32,.55);
       if(onLeft){rc=Main(new[]{"D+SPACE:600","WAIT:100","D:350","WAIT:200"});if(rc!=0)return rc;Observe("Crossed junction");onRight=MatchGameReference(junctionRight,40,.45);}
       if(!onRight||LastHealth!=5){Console.WriteLine("ROUTE STOP junction uncertain");return 6;}
       rc=Main(new[]{"D:1000","D:400","WAIT:250"});if(rc!=0)return rc;
       rc=Main(new[]{"D:1000","D:700","WAIT:200"});if(rc!=0)return rc;Observe("Verify mound");
       if(!MatchGameReference(moundRef,35,.50)){Console.WriteLine("ROUTE STOP mound uncertain");return 6;}
       rc=Main(new[]{"D+SPACE:850","D:1000","WAIT:200"});if(rc!=0)return rc;rc=Main(new[]{"D:1000","WAIT:150"});if(rc!=0)return rc;
       Observe("Verify arena");if(VerifyEntry(arena)!=0){Console.WriteLine("ROUTE STOP unverified arena progress");return 6;}return 0;
    }
    static int RetryLoop(int attempts,bool startInArena=false,bool startAtRock=false){
       if(attempts<1||attempts>24||!Safe())return 6;
       string dir=AppDomain.CurrentDomain.BaseDirectory;continuousOverlay=true;StartOverlay();routeClock.Restart();routePreviewAt=routeRateAt=0;routeFrames=0;
       try{
       using(Bitmap bench=new Bitmap(System.IO.Path.Combine(dir,"bench-reference.png")))
       using(Bitmap arena=new Bitmap(System.IO.Path.Combine(dir,"arena-reference.png")))
       using(Bitmap platform=new Bitmap(System.IO.Path.Combine(dir,"route-below-platform-v89.png")))
       using(Bitmap junctionL=new Bitmap(System.IO.Path.Combine(dir,"route-junction-left-reference.png")))
       using(Bitmap junctionR=new Bitmap(System.IO.Path.Combine(dir,"route-junction-right-reference.png")))
       using(Bitmap mound=new Bitmap(System.IO.Path.Combine(dir,"route-mound-reference.png"))){
         for(int n=1;n<=attempts&&Safe();n++){
            if(startAtRock&&n==1){int r=RunVisualRoute(platform,junctionL,junctionR,mound,arena,true);if(r!=0)return r;}else if(startInArena&&n==1){Observe("First arena");if(VerifyEntry(arena)!=0){Console.WriteLine("ROUTE STOP first arena entry unverified");return 6;}}else{Console.WriteLine("RETRY "+n+" WAIT BENCH");var wait=Stopwatch.StartNew();bool atBench=false;diagAt=-1000;
            while(wait.ElapsedMilliseconds<14000&&Safe()){
              RoutePreview();Observe("Verify respawn");if(LastHealth==5&&MatchGameReference(bench,22,.72)){atBench=true;break;}Thread.Sleep(350);
            }
            if(!atBench||!Safe()){Console.WriteLine("RETRY STOP unverified bench");return 6;}
            Thread.Sleep(800);Observe("Bench settled");if(!Safe()||LastHealth!=5||!MatchGameReference(bench,22,.72)){Console.WriteLine("RETRY STOP bench not settled");return 6;}
            Console.WriteLine("RETRY "+n+" BENCH CONFIRMED");int rc=RunVisualRoute(platform,junctionL,junctionR,mound,arena);if(rc!=0)return rc;}
            Console.WriteLine("RETRY "+n+" ARENA CONFIRMED");priorGray=null;plume.Reset();dustSample=dustSeen=-10000;dustX=-1;ceilingSample=ceilingSeen=-10000;ceilingX=-1;diagAt=diagSaveAt=-1000;
            int result=BellStart(600);Console.WriteLine("RETRY "+n+" END code="+result+" hp="+LastHealth+" silk="+LastSilk);
            if(!Safe()||(result!=7&&result!=8)){Console.WriteLine("RETRY STOP verify outcome, no blind continuation");return result;}if(result==8)Console.WriteLine("RETRY HUD uncertain; require verified bench before movement");
            Thread.Sleep(550);diagAt=-1000;
         }
       }return 0;
       }finally{continuousOverlay=false;overlayStop=true;overlayStarted=false;}
    }
    static int BoxFile(string input,string output){
        using(var src=new Bitmap(input))using(var im=new Bitmap(VW,VH,PixelFormat.Format24bppRgb)){
            using(var g=Graphics.FromImage(im))g.DrawImage(src,0,0,VW,VH);
            Console.WriteLine("BOX phase detect");var p=Detect(im);Console.WriteLine("BOX phase detected");if(p==null){Console.WriteLine("Player unknown");return 2;}
            Console.WriteLine("BOX phase player");var pb=spriteBoxes.Player(rgbBuffer,p.x,p.y,p.L,p.T,p.R,p.B);Console.WriteLine("BOX phase body scan");
            BellShape target=null;double score=0;foreach(var q in bodyVision.Scan(rgbBuffer,p.x,p.y)){
                double s=q.N*(q.Face?2.0:1.0);if(s>score){target=q;score=s;}}
            Console.WriteLine("BOX phase refine target="+(target==null?"none":target.ToString()));var eb=spriteBoxes.Boss(rgbBuffer,target,pb);Console.WriteLine("BOX phase refined");var range=RangeObservation.MeasureBoxes(pb,eb,p.x,p.y,true,0,0);
            Console.WriteLine("Hornet "+pb+" Boss "+eb+" "+range.Text);
            using(var g=Graphics.FromImage(im))using(var penP=new Pen(pb.Full?Color.Red:Color.DarkOrange,2))using(var penB=new Pen(eb.Full?Color.Lime:Color.DarkOrange,2))using(var line=new Pen(Color.Yellow,2)){
                if(pb.Valid)g.DrawRectangle(penP,pb.L,pb.T,pb.Width,pb.Height);
                if(eb.Valid)g.DrawRectangle(penB,eb.L,eb.T,eb.Width,eb.Height);
                if(range.Valid)g.DrawLine(line,range.OwnX,range.OwnY,range.NearX,range.NearY);
            }
            im.Save(output,ImageFormat.Jpeg);return range.Valid?0:3;
        }
    }
    static int Main(string[] args) {if(args.Length==1&&args[0]=="--fast-ring-test")return FastRingTest();if(args.Length==1&&args[0]=="--panel-ring-test")return PanelRingTest();if(args.Length==1&&args[0]=="--gauge-test")return SilkGauge147.Test();if(args.Length==1&&args[0]=="--pose-test")return HornetPose147.Test();if(args.Length==1&&args[0]=="--entry-test")return ArenaEntry146.Test();if(args.Length==1&&args[0]=="--burrow-test")return BurrowTracker145.Test();if(args.Length==1&&args[0]=="--temporal-test")return HudTemporal144.Test();if(args.Length==1&&args[0]=="--occlusion-test")return Occlusion144.Test();if(args.Length==1&&args[0]=="--heal-gap-test")return AdaptiveDodge.TransientHudTest();if(args.Length==1&&args[0]=="--specialist-panel-test"){using(var b=new Bitmap(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"arena-reference.png")))using(var m=MakeSpecialistView(b,new SpriteBox(),new SpriteBox(),new RangeObservation(),new ReflexCue(),-1,-1,-1,-1,-1,false,5,100,"OBS","Ruta")){m.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"specialist-panel-test.png"),ImageFormat.Png);Console.WriteLine("PASS specialist mosaic from one frame, no live capture or controls");}return 0;}if(args.Length==1&&args[0]=="--navigation-test")return NavigationCoachV142.Test();if(args.Length==1&&args[0]=="--advice-test")return BrujulaAdvice151.Test();if(args.Length==1&&args[0]=="--specialist-test")return SpecialistCoachV141.Test();if(args.Length==1&&args[0]=="--smoke-test")return PlumeTracker.EarlySmokeTest();if(args.Length==1&&args[0]=="--recovery-test")return AdaptiveDodge.RecoveryTest();if(args.Length==1&&args[0]=="--input-test")return InputResponseProbe.Test();if(args.Length==2&&args[0]=="--ring-benchmark")return RingBenchmark(args[1]);if(args.Length==1&&args[0]=="--reflex-test")return ReflexCue.Test();if(args.Length==1&&args[0]=="--hud-test")return HudGuard.Test();if(args.Length==2&&args[0]=="--hud-file")return HudGuard.FileTest(args[1]);if(args.Length==3&&args[0]=="--box-file")return BoxFile(args[1],args[2]);if(args.Length==2&&args[0]=="--rock-file")return RockFile(args[1]);if(args.Length==1&&args[0]=="--audit-learning"){var model=new AdaptiveDodge(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dodge-learning.csv"));Console.WriteLine("LEGACY "+model.Legacy+" BAD "+model.BadRows);model.Audit(Console.Out);model.ReportActions(Console.Out);return 0;}if(args.Length==1&&args[0]=="--tactic-test")return AdaptiveDodge.ReplayTacticTest();if(args.Length==1&&args[0]=="--tactic-audit"){var learner=new AdaptiveDodge(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dodge-learning.csv"));learner.TacticReport(Console.Out);return 0;}if(args.Length==1&&args[0]=="--box-test")return SpriteBoxes.Test();if(args.Length==1&&args[0]=="--threat-test")return AdaptiveDodge.ThreatTest();if(args.Length==1&&args[0]=="--jump-test")return AdaptiveDodge.JumpTest();if(args.Length==1&&args[0]=="--sight-test")return AdaptiveDodge.SightTest();if(args.Length==1&&args[0]=="--resource-test")return AdaptiveDodge.ResourceTest();if(args.Length==1&&args[0]=="--learning-test")return AdaptiveDodge.Test(); if(args.Length==2&&args[0]=="--silk-file")return SilkFile(args[1]); if(args.Length==1 && args[0]=="--viewport-test")return ViewportTest(); if(args.Length==1 && args[0]=="--self-test")return SelfTest(); SetProcessDPIAware(); if(args.Length==1&&args[0]=="--benchmark")return BenchmarkVision(); int ax,ay; if(args.Length==2&&args[0]=="--active-loop"&&Int32.TryParse(args[1],out ax)){continuousOverlay=true;try{int result=BellFight(180);Console.WriteLine("ACTIVE END code="+result);return (result==7||result==8)&&ax>1&&Safe()?RetryLoop(ax-1):result;}finally{overlayStop=true;continuousOverlay=false;overlayStarted=false;}}if(args.Length==2&&args[0]=="--retry-loop"&&Int32.TryParse(args[1],out ax))return RetryLoop(ax); if(args.Length==2&&args[0]=="--arena-loop"&&Int32.TryParse(args[1],out ax))return RetryLoop(ax,true);if(args.Length==2&&args[0]=="--rock-loop"&&Int32.TryParse(args[1],out ax))return RetryLoop(ax,false,true); if(args.Length==2&&args[0]=="--overlay-test"&&Int32.TryParse(args[1],out ax))return OverlayTest(ax); if(args.Length==3&&args[0]=="--click"&&Int32.TryParse(args[1],out ax)&&Int32.TryParse(args[2],out ay))return ClickGame(ax,ay); if(args.Length==3 && args[0]=="--live-platform" && Int32.TryParse(args[1],out ax) && Int32.TryParse(args[2],out ay))return LivePlatform(ax,ay); if(args.Length==2 && args[0]=="--air-defense" && Int32.TryParse(args[1],out ax))return AirDefense(ax); if(args.Length==1&&args[0]=="--ball-scan-file"){using(Bitmap b=new Bitmap(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"current-game.png"))){Detect(b);foreach(var c in FindBalls(null))Console.WriteLine(c);}return 0;} if(args.Length==2 && args[0]=="--bell-start" && Int32.TryParse(args[1],out ax))return BellStart(ax); if(args.Length==2 && args[0]=="--bell-fight" && Int32.TryParse(args[1],out ax))return BellFight(ax); if(args.Length==3 && args[0]=="--moss-cross" && Int32.TryParse(args[1],out ax)&&(args[2]=="A"||args[2]=="D"))return MossCross(ax,args[2]=="A"?-1:1); if(args.Length==3 && args[0]=="--moss-pass" && Int32.TryParse(args[1],out ax)&&(args[2]=="A"||args[2]=="D"))return MossPass(ax,args[2]=="A"?-1:1); if(args.Length==2 && args[0]=="--moss-fight" && Int32.TryParse(args[1],out ax)){MossFight=true;return LiveFight(ax);} if(args.Length==2 && args[0]=="--live-fight" && Int32.TryParse(args[1],out ax))return LiveFight(ax); if(args.Length==1 && args[0]=="--toggle-pause")return TogglePause()?0:4; if(args.Length==2 && args[0]=="--fight-pause")return FightAndPause(args[1]); if(args.Length==2 && args[0]=="--cross-pause") {try{return CrossGap(args[1]);}finally{TogglePause();}} if(args.Length==1 && args[0]=="--landing-check")return Safe()&&Observe("Landing check start")&&LastHealth>0&&VerifyLanding(LastHealth)?0:8; if(args.Length==1&&args[0]=="--heal")return Heal(false)?0:8; if(args.Length==2 && args[0]=="--cross-gap") return CrossGap(args[1]); if(args.Length==1 && args[0]=="--vision-live") return VisionLive(); if(args.Length==1 && args[0]=="--terrain"){if(!Observe("Terrain"))return 6;Console.WriteLine(TerrainSummary());return 0;} if(args.Length==1 && args[0]=="--scan") return ScanTargets(); if(args.Length==2 && args[0]=="--pogo-target") {VisuallyConfirmedPogo=true;return Pogo(args[1]);} if(args.Length==2 && args[0]=="--pogo") return Pogo(args[1]); if(args.Length==2 && args[0]=="--navigate") return Navigate(args[1],true); if(args.Length==2 && args[0]=="--walk") return Navigate(args[1],false); if(args.Length==1 && args[0]=="--fight-local") {LocalTargetSearch=true;return FightLocal();} if(args.Length==1 && args[0]=="--snapshot") { if(!IsGameFocused())return 6; Observe("Snapshot"); if(!IsGameFocused())return 6; captureBuffer.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"current-game.png"),System.Drawing.Imaging.ImageFormat.Png);return 0;} if(args.Length==1 && args[0]=="--observe") return Observe("Current frame")?0:6;
        if(args.Length==1 && args[0]=="--check") {
            bool focused=IsGameFocused(); Console.WriteLine(focused?"Silksong is focused.":"Silksong is not focused."); return focused?0:2;
        }
        List<Step> steps;
        bool validate=args.Length>0 && args[0]=="--validate"; bool trace=args.Length>0 && args[0]=="--trace"; bool guard=args.Length>0 && args[0]=="--guarded";
        if(!Parse(args,(validate||trace||guard)?1:0,out steps)) {
            Console.Error.WriteLine("Use A:100 D+SPACE:300 X:100 WAIT:200. 1-10 steps, 50-1000ms each, <=5000ms total.");
            return 2;
        }
        if(validate) { Console.WriteLine("Valid sequence. No input sent."); return 0; }
        if(!Safe()) { Console.Error.WriteLine("Silksong must be foreground. No input sent."); return 3; }
        if((trace||guard)&&!Observe("Before")) return 6; int initialHealth=LastHealth; if(guard&&initialHealth<1) return 6; var active=new List<uint>();
        Stopwatch whole=Stopwatch.StartNew();
        try {
            foreach(Step step in steps) {
                if(!Safe()) { Console.Error.WriteLine("Stopped: focus changed or Escape pressed."); return 4; }
                for(int i=active.Count-1;i>=0;i--) if(!step.Keys.Contains(active[i])) {
                    Key(active[i],true); active.RemoveAt(i);
                }
                foreach(uint key in step.Keys) {
                    if(!Safe()) { Console.Error.WriteLine("Stopped before next key."); return 4; }
                    if(!active.Contains(key)) { Key(key,false); active.Add(key); }
                }
                Stopwatch watch=Stopwatch.StartNew();
                while(watch.ElapsedMilliseconds<step.Ms) {
                    if(!Safe()) { Console.Error.WriteLine("Stopped: focus changed or Escape pressed."); return 4; }
                    if(continuousOverlay)RoutePreview();Thread.Sleep(5);
                }
                Console.WriteLine(step.Label+" "+step.Ms+"ms");                 if(trace||guard) {
                    bool located=Observe("After "+step.Label);
                    if(guard&&(!located||LastHealth<initialHealth)) {
                        for(int i=active.Count-1;i>=0;i--) Key(active[i],true);
                        active.Clear();
                        Thread.Sleep(120);
                        bool recovered=Observe("Recheck");
                        if(!recovered||LastHealth<initialHealth) {
                            Console.WriteLine("Guard stopped: character uncertain or health decreased."); return 7;
                        }
                    }
                }
            }
            Console.WriteLine("Sequence completed in "+whole.ElapsedMilliseconds+"ms.");
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e.Message); return 5; }
        finally {
            for(int i=active.Count-1;i>=0;i--) try { Key(active[i],true); } catch(Exception e) { Console.Error.WriteLine("Release failed: "+e.Message); }
        }
    }
}









































































