// V96-Go. No input, capture, game APIs or background workers in this module.
// Each fight publishes one immutable journal only after controls are released.
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;

internal enum Skill { Charge, Landing, Roll, Fall, Attack, Heal, Smoke, Spear, SmokeReturn, SmokeConfidence, Evade, AttackJump, Lateral }
internal struct Pick {
    public readonly Skill Kind;
    public readonly int Context, Arm, Share;
    public readonly bool Adaptive;
    public Pick(Skill k,int c,int a,int pct,bool adaptive) {
        Kind=k; Context=c; Arm=a; Share=pct; Adaptive=adaptive;
    }
}

internal sealed partial class AdaptiveDodge {
    public static readonly double[] Lead={.30,.38,.24};
    public static readonly int[] Hold={680,750,620}; public static int UncertainSmokeDuration(int a,bool tall){return (tall?new[]{200,320,120}:new[]{280,420,160})[a];}public static int SmokeDuration(int a,bool tall){return (tall?new[]{280,380,480}:new[]{410,510,620})[a];}
    const int Families=13, Contexts=4;
    readonly double[,,] count=new double[Families,Contexts,3], wins=new double[Families,Contexts,3];
    readonly int[,] visits=new int[Families,Contexts], legacyN=new int[8,3], legacyWins=new int[8,3];
    readonly string folder;
    readonly string session=Guid.NewGuid().ToString("N");
    readonly List<string> rows=new List<string>();
    readonly HashSet<string> loaded=new HashSet<string>(StringComparer.Ordinal);
    readonly Dictionary<string,string> reviews=new Dictionary<string,string>(StringComparer.Ordinal);
    readonly Trial[] pending=new Trial[3]; // defence, attack, heal
    int serial;
    bool finished, published;
    public int Legacy, BadRows, ConfirmedHits, ConfirmedMisses, Commands, ObservedOk, ObservedBad, Weak, Unknown, AdaptiveCount;
    public long LastAttackAt=-10000;
    public int Events { get { return rows.Count; } }
    public string Session { get { return session; } }
    public string LastId { get; private set; }
    public string LastOutcome { get; private set; }

    static bool Number(string s,out int val) {
        return int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out val);
    }
    static bool ValidId(string key) {
        if(key.Length<34 || key[32]!='-') return false;
        Guid g; int i;
        return Guid.TryParseExact(key.Substring(0,32),"N",out g) && Number(key.Substring(33),out i) && i>0;
    }
    public AdaptiveDodge(string legacyFile) {
        if(legacyFile==null) return;
        folder=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(legacyFile)),"go-learning-v1");
        if(File.Exists(legacyFile)) foreach(string line in File.ReadLines(legacyFile)) {
            string[] s=line.Split(','); int c,a,y;
            if(s.Length!=3 || !Number(s[0],out c) || c>=8 || !Number(s[1],out a) || a>=3 ||
               !Number(s[2],out y) || y>1) {BadRows++;continue;}
            legacyN[c,a]++; legacyWins[c,a]+=y; Legacy++;
        }
        // Historical labels are weak priors. A large old CSV cannot overwhelm new outcomes.
        for(int c=0;c<8;c++) for(int a=0;a<3;a++) {
            int n=legacyN[c,a]; if(n==0)continue;
            double weight=Math.Min(4,n*.25);
            int k=c<4?0:6, cx=c%4; count[k,cx,a]=weight; wins[k,cx,a]=weight*legacyWins[c,a]/n;
        }
        if(!Directory.Exists(folder)) return;
        string labels=Path.Combine(folder,"reviews.csv");
        if(File.Exists(labels)) foreach(string line in File.ReadLines(labels)) {
            string[] s=line.Split(',');
            if(s.Length!=2 || !ValidId(s[0]) || (s[1]!="HIT" && s[1]!="MISS")) {BadRows++;continue;}
            string old;
            if(reviews.TryGetValue(s[0],out old) && old!=s[1]) {reviews[s[0]]="CONFLICT";BadRows++;}
            else reviews[s[0]]=s[1];
        }
        string[] files=Directory.GetFiles(folder,"fight-*.csv"); Array.Sort(files,StringComparer.Ordinal);
        foreach(string f in files) foreach(string line in File.ReadLines(f)) Load(line);
        LoadChoices(); LoadResources(); LoadSight(); LoadRisk(); LoadReflex();
    }
    sealed class Counts {internal int N,Auto,Ok,Damage,Silk,Hit,Miss,Unknown;}
    readonly Counts[,,] audit=new Counts[Families,Contexts,3];
    public void Audit(TextWriter output) {
        output.WriteLine("skill,context,arm,events,adaptive,observed_ok,damage,unreviewed_proxy,unknown,reviewed_hits,reviewed_misses,reviewed_hit_rate,review_coverage,effective_weight,posterior_mean,model_share_pct");
        for(int k=0;k<Families;k++)for(int c=0;c<Contexts;c++)for(int a=0;a<3;a++) {
            Counts d=audit[k,c,a];if(d==null && Weight((Skill)k,c,a)==0)continue;
            if(d==null)d=new Counts();
            int labelled=d.Hit+d.Miss;
            string rate=labelled==0?"NA":((double)d.Hit/labelled).ToString("F4",CultureInfo.InvariantCulture);
            string coverage=(k!=4&&k!=7) || d.N==0?"NA":((double)labelled/d.N).ToString("F4",CultureInfo.InvariantCulture);
            output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13:F3},{14:F4},{15}",
                (Skill)k,c,a,d.N,d.Auto,d.Ok,d.Damage,d.Silk,d.Unknown,d.Hit,d.Miss,rate,coverage,
                Weight((Skill)k,c,a),Value((Skill)k,c,a),Share((Skill)k,c)));
        }
    }
    void Load(string line) {
        string[] s=line.Split(','); int k,c,a,automatic,hp,share;
        long t;
        if(s.Length!=10 || s[0]!="G1" || !ValidId(s[1]) || !Number(s[2],out k) || k>=Families ||
           !Number(s[3],out c) || c>=Contexts || !Number(s[4],out a) || a>=3 ||
           !Number(s[5],out automatic) || automatic>1 || !Number(s[6],out share) || share>100 ||
           !long.TryParse(s[7],NumberStyles.None,CultureInfo.InvariantCulture,out t) ||
           !Number(s[8],out hp) || hp<1 || hp>5 ||
           !(s[9]=="unknown" || ((k==11||k==12) && s[9]=="rangefail") || (k==4 ? s[9]=="silk" : k==7 ? s[9]=="damage" : (s[9]=="ok" || s[9]=="damage"))) ||
           !loaded.Add(s[1])) {BadRows++;return;}
        History++; sourceKind.Add(s[1],(Skill)k); sourceResult.Add(s[1],s[9]);
        visits[k,c]++;
        if(audit[k,c,a]==null)audit[k,c,a]=new Counts();
        Counts stats=audit[k,c,a];stats.N++;stats.Auto+=automatic;
        string label;
        if((k==4||k==7) && reviews.TryGetValue(s[1],out label)) {
            if(label=="HIT") {Update(k,c,a,1,1); ConfirmedHits++;stats.Hit++;}
            if(label=="MISS") {Update(k,c,a,0,1); ConfirmedMisses++;stats.Miss++;}
            if(label=="CONFLICT")stats.Unknown++;
            return; // A conflicting review also suppresses the provisional signal.
        }
        switch(s[9]) {
            case "ok": stats.Ok++;break;
            case "damage": stats.Damage++;break;
            case "silk": stats.Silk++;break;
            default: stats.Unknown++;break;
        }
        Score(k,c,a,s[9]);
    }
    void Update(int k,int c,int a,double reward,double weight) {
        count[k,c,a]+=weight; wins[k,c,a]+=reward*weight;
    }
    void Score(int k,int c,int a,string result) {
        if(result=="ok" || result=="damage" || result=="rangefail") Update(k,c,a,result=="ok"?1:0,1);
        // A silk rise is NOT proof of a hit. Cap all unreviewed credit per arm.
        else if(result=="silk" && weakMass[k,c,a]<.9999) {
            weakMass[k,c,a]+=.125; Update(k,c,a,1,.125);
        }
    }
    readonly double[,,] weakMass=new double[Families,Contexts,3];
    public double Weight(Skill k,int c,int a) {return count[(int)k,c,a];}
    public double Value(Skill k,int c,int a) {return (wins[(int)k,c,a]+1)/(Weight(k,c,a)+2);}
    public int Best(Skill kind,int c) {
        int best=0;
        for(int i=1;i<3;i++) if(Value(kind,c,i)>Value(kind,c,best)+.000001) best=i;
        return best;
    }
    public int Share(Skill kind,int c) {
        double n=Weight(kind,c,0)+Weight(kind,c,1)+Weight(kind,c,2);
        if((kind==Skill.Attack || kind==Skill.Smoke) && n>=.5 && n<2) return 25;
        return n<2?0:n<6?25:n<14?50:80;
    }
    public Pick Choose(Skill kind,int c,int hp) {
        int k=(int)kind, v=visits[k,c], share=Share(kind,c);
        int baseline=0;
        if(kind==Skill.Charge || kind==Skill.Smoke) { int lc=c+(kind==Skill.Smoke?4:0);
            for(int a=1;a<3;a++) if((legacyWins[lc,a]+1.0)/(legacyN[lc,a]+2) >
                (legacyWins[lc,baseline]+1.0)/(legacyN[lc,baseline]+2)) baseline=a;
        }
        // Never reroll every frame. Deterministic scheduling survives restarts.
        bool adaptive=((v*37L+13)%100)<share;
        int arm=adaptive?Best(kind,c):baseline;
        // Bounded probes after warm-up. Never explore on one/two masks.
        if(adaptive && hp>=3 && (v%4==3 || v%5==1)) {
            int least=0;
            for(int i=1;i<3;i++) if(Weight(kind,c,i)<Weight(kind,c,least)) least=i;
            if(Weight(kind,c,least)<2) arm=least;
        }
        return new Pick(kind,c,arm,share,adaptive);
    }

    public Pick ChooseAvailable(Skill kind,int c,int hp,int mask){
        Pick q=Choose(kind,c,hp);if((mask&(1<<q.Arm))!=0)return q;
        int best=-1;double value=-1;for(int a=0;a<3;a++)if((mask&(1<<a))!=0&&Value(kind,c,a)>value){best=a;value=Value(kind,c,a);}
        return best<0?q:new Pick(kind,c,best,q.Share,true);
    }
    sealed class Trial {
        internal Pick Pick;
        internal string Id;
        internal long Start, Last, ClearSince=-1, DamageSince=-1, GainSince=-1, RiseSince=-1;
        internal int Hp, Silk, Frames, X,Y, Bad, Good;
        internal double WorldX, WorldY;
        internal bool Moved, Spent, Nearby, Rise, Contaminated, Exposed,LostPose;internal long MissingSince=-1;
        internal int MotionFrames,RangeFrames;
        internal bool OpenedGap;
        internal Decision? Decision;
    }
    static int Slot(Skill kind) {return (kind==Skill.Attack||kind==Skill.Spear)?1:kind==Skill.Heal?2:0;}
    public bool Active(Skill kind) {
        Trial t=pending[Slot(kind)]; return t!=null && t.Pick.Kind==kind;
    }
    public Pick CurrentDefence {get{return pending[0].Pick;}}
    public bool Defending {get{return pending[0]!=null;}}
    // Call only after an actual command. Never start from a proposal, wait or veto.
    public void Begin(Pick pick,long now,int hp,int silk,int x,int y) {
        if(finished || hp<1 || hp>5 || now<0 || silk<0 || silk>100) return;
        int slot=Slot(pick.Kind);
        if(pending[slot]!=null) End(slot,"unknown");
        if(pick.Kind==Skill.Heal) {
            if(pending[1]!=null) End(1,"unknown");
            if(pending[0]!=null) End(0,"unknown");
        }
        // A spent bind may complete after its key was released. Keep its HUD evidence alive.
        if(slot!=2 && pending[2]!=null && !pending[2].Spent) End(2,"unknown");
        LastId=session+"-"+(++serial).ToString(CultureInfo.InvariantCulture);
        var t=new Trial{Id=LastId,Pick=pick,Start=now,Last=now,Hp=hp,Silk=silk,X=x,Y=y};
        pending[slot]=t;
        if(slot==1) {if(pick.Kind==Skill.Attack)Commands++; t.Contaminated=now-LastAttackAt<320; LastAttackAt=now;}
        if(pick.Adaptive) AdaptiveCount++;
        visits[(int)pick.Kind,pick.Context]++;
        Console.WriteLine("GO begin "+t.Id+" t="+now+" "+pick.Kind+" c="+pick.Context+
            " arm="+pick.Arm+" model="+pick.Adaptive+" share="+pick.Share);
    }
    public void Lost() {
        StopWait();
        for(int i=0;i<3;i++) if(pending[i]!=null) End(i,"unknown");
    }
    public void TransientVisionGap(long now,bool poseKnown) {
        StopWait();
        if(pending[1]!=null)End(1,"unknown");
        Trial d=pending[0];if(d!=null){if(now-d.Last>140||now<d.Last)End(0,"unknown");else{d.LostPose=true;d.MissingSince=now;d.Bad=0;d.DamageSince=-1;d.ClearSince=-1;}}
        Trial h=pending[2];if(h!=null){if(now<h.Last||now-h.Last>900||now-h.Start>=2700)End(2,"unknown");else{h.Good=0;h.GainSince=-1;h.Bad=0;h.DamageSince=-1;}}
    }
    public static int TransientHudTest(){
      var q=new AdaptiveDodge(null);q.Begin(q.Choose(Skill.Heal,2,3),0,3,100,320,290);
      for(int t=50;t<=950;t+=50)q.ObserveHealHud(t,3,t>=300?0:100);
      for(int t=1000;t<=1500;t+=50)q.TransientVisionGap(t,true);
      for(int t=1550;t<=1850;t+=50)q.ObserveHealHud(t,5,0);
      if(q.ObservedOk!=1)return 1;
      var a=new AdaptiveDodge(null);a.Begin(a.Choose(Skill.Heal,2,3),0,3,100,320,290);a.TransientVisionGap(1000,false);
      for(int t=1100;t<=1400;t+=50)a.ObserveHealHud(t,5,0);if(a.ObservedOk!=0||a.Unknown!=1)return 2;
      Console.WriteLine("PASS spent bind retained through short occlusion; sustained real gain; stale evidence censored");return 0;
    }
    public void CancelDefence() { if(pending[0]!=null) End(0,"unknown"); }
    public void ObserveHealHud(long now,int hp,int silk){ObserveHudOnly(now,hp,silk);}
    public void ObserveHudOnly(long now,int hp,int silk){
        if(finished||hp<1||hp>5||silk<0||silk>100)return;
        WatchWait(now,hp);
        bool overlap=(pending[0]!=null?1:0)+(pending[1]!=null?1:0)+(pending[2]!=null?1:0)>1;
        for(int i=0;i<3;i++){
            Trial t=pending[i];if(t==null)continue;
            if(now<t.Last||(i!=2&&now-t.Last>140)||(i==2&&now-t.Last>900)){End(i,"unknown");continue;}if(now==t.Last)continue;
            long age=now-t.Start;t.Last=now;t.Frames++;
            if(i!=2){if(t.MissingSince<0)t.MissingSince=now;if(now-t.MissingSince>=120)t.LostPose=true;}
            if(hp<t.Hp){if(t.DamageSince<0)t.DamageSince=now;t.Bad++;if(t.Bad>=3&&now-t.DamageSince>=35){
                if(overlap){End(i,"unknown");continue;}
                t.Exposed=i==1&&t.Pick.Kind==Skill.Attack;End(i,t.Exposed?"unknown":"damage");continue;
            }}else{t.Bad=0;t.DamageSince=-1;}
            if(i==2){if(silk<=t.Silk-40)t.Spent=true;if(hp>t.Hp){if(t.GainSince<0)t.GainSince=now;t.Good++;}else{t.GainSince=-1;t.Good=0;}
                if(t.Spent&&age>=850&&t.Good>=3&&now-t.GainSince>=60){End(2,"ok");continue;}if(age>=2700)End(2,"unknown");
            }else if(age>=(i==0?1200:t.Pick.Kind==Skill.Spear?700:300))End(i,"unknown");
        }
    }
    // One sample per fresh, reliable frame. World deltas are relative to the background.
    public void Observe(long now,int hp,int silk,int px,int py,int dx,int dy,bool camera,
                        bool threat,bool nearBoss,int separation=-1) {
        if(finished) return;
        if(hp<1 || hp>5 || silk<0 || silk>100) { Lost();return; }
        WatchWait(now,hp);
        bool overlap=(pending[0]!=null?1:0)+(pending[1]!=null?1:0)+(pending[2]!=null?1:0)>1;
        for(int i=0;i<3;i++) {
            Trial t=pending[i]; if(t==null) continue;
            long age=now-t.Start;
            if(now<t.Last || (i!=2&&now-t.Last>140) || (i==2&&now-t.Last>900)) {End(i,"unknown");continue;}
            if(now==t.Last) continue;
            t.Frames++; t.Last=now;if(t.MissingSince>=0){t.X=px;t.Y=py;t.MissingSince=-1;}
            if(hp<t.Hp) {
                if(t.DamageSince<0)t.DamageSince=now;
                t.Bad++;
            } else {t.Bad=0;t.DamageSince=-1;}
            if(t.Bad>=3 && now-t.DamageSince>=35) {
                // One sustained loss cannot be assigned to two concurrent orders.
                if(overlap) {End(i,"unknown");continue;}
                t.Exposed=i==1 && t.Pick.Kind==Skill.Attack;
                End(i,t.Exposed?"unknown":"damage");continue;
            }
            if(i==0) {
                if(camera && Math.Abs(dx)<=43 && Math.Abs(dy)<=27) {
                    int sx=px-t.X-dx, sy=py-t.Y-dy;
                    if(Math.Abs(sx)<=46 && Math.Abs(sy)<=46) {
                        t.WorldX+=sx; t.WorldY+=sy;
                        bool jump=t.Pick.Kind==Skill.Roll || t.Pick.Kind==Skill.Charge || t.Pick.Kind==Skill.AttackJump;
                        if(jump ? t.WorldY<=-24 : Math.Abs(t.WorldX)>=22) t.Moved=true;
                        t.MotionFrames++;
                    }
                }
                if(t.Pick.Kind==Skill.Evade && t.Decision.HasValue && separation>=0 &&
                   separation>=Math.Abs(t.Decision.Value.Frame.DX)+18 && t.Moved)t.OpenedGap=true;
                t.X=px;t.Y=py;
                if(threat)t.ClearSince=-1;
                else if(t.ClearSince<0)t.ClearSince=now;
                int horizon=t.Pick.Kind==Skill.Charge?1100:t.Pick.Kind==Skill.Landing?840:(t.Pick.Kind==Skill.Smoke||t.Pick.Kind==Skill.SmokeConfidence)?1100:900;
                if(age>=horizon) {
                    if(t.Bad>0 && age<horizon+120)continue;
                    bool safe=!t.LostPose&&t.Bad==0 && t.Frames>=8 && t.Moved && t.MotionFrames*4>=t.Frames*3 &&
                              ((t.Pick.Kind!=Skill.Evade && t.Pick.Kind!=Skill.AttackJump && t.Pick.Kind!=Skill.Lateral) || t.OpenedGap) && hp==t.Hp &&
                              t.ClearSince>=0 && now-t.ClearSince>=120;
                    bool failedRange=(t.Pick.Kind==Skill.AttackJump||t.Pick.Kind==Skill.Lateral)&&!t.OpenedGap&&!t.LostPose&&t.Bad==0&&t.Moved&&t.RangeFrames*4>=t.Frames*3; End(i,safe?"ok":failedRange?"rangefail":"unknown");
                }
            } else if(i==1&&t.Pick.Kind==Skill.Spear) {if(age>=700)End(i,"unknown");} else if(i==1) {
                if(age<=155 && nearBoss)t.Nearby=true;
                int delta=silk-t.Silk;
                if(hp!=t.Hp || delta < -3 || delta>24 || threat)t.Contaminated=true;
                if(delta>=5 && age>=45 && age<=220) {
                    if(t.RiseSince<0)t.RiseSince=now;
                    if(now-t.RiseSince>=35)t.Rise=true;
                } else if(delta<5) {t.RiseSince=-1;t.Rise=false;}
                if(age>=220) {
                    bool proxy=!t.LostPose&&!t.Contaminated && t.Nearby && t.Silk<90 && t.Rise &&
                               t.Frames>=5 && age<=300;
                    End(i,proxy?"silk":"unknown");
                }
            } else {
                if(silk<=t.Silk-40)t.Spent=true;
                if(hp>t.Hp) {
                    if(t.GainSince<0)t.GainSince=now;
                    t.Good++;
                } else {t.Good=0;t.GainSince=-1;}
                if(t.Spent && age>=850 && t.Good>=3 && now-t.GainSince>=60) End(i,"ok");
                else if(age>=2700)End(i,"unknown");
            }
        }
    }
    void End(int slot,string result) {
        Trial t=pending[slot]; pending[slot]=null; LastOutcome=result;
        Pick q=t.Pick;
        if(result=="ok")ObservedOk++; else if(result=="damage")ObservedBad++;
        else if(result=="silk")Weak++; else Unknown++;
        Score((int)q.Kind,q.Context,q.Arm,result);
        ResolveChoice(t,result);
        rows.Add(string.Format(CultureInfo.InvariantCulture,"G1,{0},{1},{2},{3},{4},{5},{6},{7},{8}",
            t.Id,(int)q.Kind,q.Context,q.Arm,q.Adaptive?1:0,q.Share,t.Start,t.Hp,result));
        Console.WriteLine("GO outcome "+t.Id+" "+q.Kind+" "+result);
    }
    // Called only for a run of fresh zero-mask readings, never on timeout or focus loss.
    public void ZeroRun(bool supported) {
        if(supported && pending[0]!=null) End(0,"damage");
        if(supported && pending[2]!=null) End(2,"damage");
        Lost();
    }
    public void Finish() {
        if(!finished) {
            Lost(); finished=true;
            Console.WriteLine("GO choices session="+session+" total="+choices.Count+
                " multi="+Multi+" overrides="+Changes+" probes="+Probes+" waits="+Passive+
                " G1history="+History+" A2history="+ChoiceHistory+" learnedTotal="+Learned+" badA2="+ChoiceInvalid);
            Console.WriteLine("GO summary session="+session+" orders="+Commands+" provisional="+Weak+
                " reviewedHitsHistory="+ConfirmedHits+" reviewedMissesHistory="+ConfirmedMisses+
                " observedOK="+ObservedOk+" damage="+ObservedBad+" unknown="+Unknown+
                " adaptive="+AdaptiveCount+"/"+Events+" invalidRows="+BadRows);
        }
        if(published || folder==null || rows.Count==0){PublishChoices();return;}
        try {
            Directory.CreateDirectory(folder);
            string file=Path.Combine(folder,"fight-"+session+".csv");
            using(var f=new FileStream(file+".tmp",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var w=new StreamWriter(f,new System.Text.UTF8Encoding(false))) {
                foreach(string row in rows)w.WriteLine(row);
                w.Flush(); f.Flush(true);
            }
            File.Move(file+".tmp",file); published=true; PublishChoices();
        } catch(IOException e) {Console.Error.WriteLine("GO UNSAVED "+session+" "+e.Message);}
          catch(UnauthorizedAccessException e) {Console.Error.WriteLine("GO UNSAVED "+session+" "+e.Message);}
    }
    public static int Test() {
        var q=new AdaptiveDodge(null); Pick p=q.Choose(Skill.Charge,0,5);
        q.Begin(p,0,5,0,300,285);
        for(int t=50;t<=1100;t+=50)q.Observe(t,5,0,300,285,0,0,true,false,false);
        if(q.Unknown!=1 || q.ObservedOk!=0)return 1; var sm=q.Choose(Skill.Smoke,0,5);q.Begin(sm,1200,5,0,300,285);for(int t=1250;t<=2350;t+=50)q.Observe(t,5,0,Math.Min(340,300+(t-1200)/5),285,0,0,true,false,false);if(q.ObservedOk!=1)return 2;var sp=q.Choose(Skill.Spear,1,5);q.Begin(sp,2400,5,100,340,285);for(int t=2450;t<=3150;t+=50)q.Observe(t,5,40,340,285,0,0,true,false,true);if(q.ObservedOk!=1||q.LastOutcome!="unknown")return 3;var he=q.Choose(Skill.Heal,0,1);q.Begin(he,3200,1,100,340,285);for(int t=3250;t<=5100;t+=50)q.ObserveHealHud(t,t>=4850?4:1,0);if(q.ObservedOk!=2)return 4;Console.WriteLine("PASS HUD-only healing confirms real mask gain");Console.WriteLine("PASS stationary receives no reward; smoke lateral movement observed");return 0;
    }
}

// Pure geometry and timing used by both the controller and the offline test harness.
internal sealed class GoWindows {
    public int L,R,Direction;
    public long Until=-1;
    public Pick Landing;
    public void Project(long now,int px,int l,int r,int bottom,double vx,double vy,Pick pick) {
        if(now>=Until) Landing=pick;
        int a=Landing.Arm;
        double eta=Math.Max(.06,Math.Min(.40,(285-bottom)/Math.Max(100,vy)));
        int margin=a==1?78:a==2?54:65;
        int lead=(int)Math.Max(-105,Math.Min(105,vx*(eta+(a==1?.04:a==2?-.025:0))));
        L=l+lead-margin; R=r+lead+margin;
        Direction=px-L<=R-px ? -1:1;
        if((px<145 && Direction<0) || (px>495 && Direction>0))Direction=-Direction;
        Until=now+(long)(eta*1000)+(a==1?165:a==2?100:130);
    }
    public void Shift(int dx) {L+=dx; R+=dx;}
    public bool Risk(long now,int x) {return now<Until && x>=L && x<=R;}
    // Filter before ranking; a rejected ring must not hide the next valid danger.
    public static bool ValidBell(int life,double score,int x,int y,int l,int top,int r,int bottom) {
        return life>=5 && score>=95 &&
            !(l<r && x>=l-10 && x<=r+10 && y>=top-10 && y<=bottom+10);
    }
    public static bool FallingBell(int rx,int ry,double vx,double vy) {
        if(ry>=0 || ry<=-150 || vy<=150) return false;
        double eta=Math.Min(.24,-ry/vy);
        double impact=rx+Math.Max(-60,Math.Min(60,vx*eta));
        return Math.Abs(rx)<50 || (Math.Abs(rx)<=98 && Math.Abs(impact)<40);
    }
    public static int BellSide(int x,int bx,double vx,double vy,int by,int y,int a) {
        double eta=Math.Min(.24,Math.Max(0,(y-by)/Math.Max(150,vy)));
        double target=bx+Math.Max(-60,Math.Min(60,vx*eta*(a==1?1.25:a==2?.75:1)));
        if(x<145)return 1; if(x>495)return -1;
        return target>=x?-1:1;
    }
    public static int RollHold(int arm) {return arm==1?740:arm==2?620:680;}
    public static int FallHold(int arm) {return arm==1?215:arm==2?125:165;}
    public static int AttackWait(int arm) {return arm==1?255:arm==2?280:230;}
    long readyAt=-1, lastCandidate=-10000;
    int priorContext=-1, priorFace;
    public bool AttackReady(long now,int c,int face,int arm,bool candidate) {
        if(!candidate) {priorContext=-1; return false;}
        if(c!=priorContext || face!=priorFace || now-lastCandidate>80 || now<lastCandidate) readyAt=now;
        lastCandidate=now; priorContext=c; priorFace=face;
        return now-readyAt>=(arm==1?18:arm==2?32:0);
    }
    long clearAt=-1;
    int window=-1;
    public bool CanBind(long now,int context,bool candidate,bool danger,int arm) {
        if(!candidate || danger) {clearAt=-1;window=-1;return false;}
        if(window!=context || now<clearAt) {window=context;clearAt=now;}
        int wait=context==0 ? (arm==1?95:arm==2?35:60) : (arm==1?55:arm==2?15:30);
        return now-clearAt>=wait;
    }
}





